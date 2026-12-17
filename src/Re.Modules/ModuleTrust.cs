using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Re.GameKit;
using Re.Module.Sdk;
using System.Runtime.InteropServices;

namespace Re.Modules;

/// <summary>The trust evidence the loader established for one installed module. A signed module
/// passed both its digest and its public-key signature check; a digest-only module passed the bytes
/// check but has no publisher identity. The enum is evidence, not a permission grant.</summary>
public enum ModuleVerification
{
    /// <summary>No digest or signature was declared; the module loaded only under permissive trust.</summary>
    Unsigned,

    /// <summary>A declared assembly digest matched, but no signature was declared.</summary>
    DigestOnly,

    /// <summary>A declared digest matched and the manifest signature verified against a trusted key
    /// over a signature-version-2, 3 or 4 payload, so every listed file matched too. Pinned trust
    /// admits only version 4; permissive trust also accepts version 2 as file integrity without a
    /// declaration binding.</summary>
    Signed,

    /// <summary>A declared digest matched and a signature-version-1 signature verified against the
    /// pinned key. Only the entry assembly bytes were covered; sibling files were not.</summary>
    SignedEntryOnly,

    /// <summary>The manifest matched a signed revocation entry; the loader refuses it even when
    /// its digest and signature are otherwise valid.</summary>
    Revoked,
}

/// <summary>How the loader treats the optional digest and signature a module manifest carries.
/// Modules are trusted startup code, not sandboxed plugins; this policy only decides which bytes
/// the host agrees to execute.</summary>
public enum ModuleTrustMode
{
    /// <summary>Unsigned modules load. A digest or signature that is present is still verified, so a
    /// tampered or unverifiable claim fails closed.</summary>
    Permissive,

    /// <summary>Every module must carry a matching assembly digest and a signature version 4 from
    /// the configured public key. An unsigned module is refused, and so is a version-3 signature:
    /// it binds the declarations but not the normalized dependency graph, so an entry point, kind,
    /// execution mode, settings, capability, game or requires range could be changed after
    /// signing.</summary>
    Pinned,
}

/// <summary>One key in a deployment's ordered trust set. A key is materialized either from a PEM
/// file (<see cref="Path"/>) or from an embedded PEM (<see cref="Pem"/>). The id is the stable label
/// a verification reports when this key matches; it is never a permission grant.</summary>
public sealed record ModuleTrustKey(string Id, string? Path = null, string? Pem = null)
{
    /// <summary>A key loaded from a PEM file.</summary>
    public static ModuleTrustKey FromPath(string id, string path) => new(id, Path: path);

    /// <summary>A key loaded from an embedded PEM string.</summary>
    public static ModuleTrustKey FromPem(string id, string pem) => new(id, Pem: pem);
}

/// <summary>A resolved public key with the stable identity a verification reports. The caller owns
/// the key and disposes the material when its scan completes.</summary>
public sealed class ModuleTrustKeyMaterial(string id, ECDsa key, string sha256) : IDisposable
{
    /// <summary>The configured key id.</summary>
    public string Id { get; } = id;

    /// <summary>The imported P-256 public key.</summary>
    public ECDsa Key { get; } = key;

    /// <summary>Lowercase SHA-256 of the key's SubjectPublicKeyInfo.</summary>
    public string Sha256 { get; } = sha256;

    /// <inheritdoc />
    public void Dispose() => Key.Dispose();
}

/// <summary>An ordered set of resolved trust keys. Disposing it releases every imported key.</summary>
public sealed class ModuleTrustKeySet : IDisposable
{
    /// <summary>An empty set carrying one configuration diagnostic.</summary>
    public static ModuleTrustKeySet Empty { get; } = new([], null);

    internal ModuleTrustKeySet(
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? error)
    {
        Keys = keys;
        Error = error;
    }

    /// <summary>The keys in configuration order. Verification tries them in that order.</summary>
    public IReadOnlyList<ModuleTrustKeyMaterial> Keys { get; }

    /// <summary>Why a configured key could not be loaded, or null when every key loaded.</summary>
    public string? Error { get; }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var key in Keys)
            key.Dispose();
    }
}

/// <summary>The trust settings a module scan runs under. Defaults to permissive so an existing
/// unsigned installation keeps loading; a distribution can pin one key or an ordered key set.</summary>
public sealed record ModuleTrustPolicy(
    ModuleTrustMode Mode = ModuleTrustMode.Permissive,
    string? PublicKeyPath = null)
{
    /// <summary>An in-memory public key PEM used when <see cref="PublicKeyPath"/> is absent. The
    /// launcher uses it for the official release key; a deployment file path still wins.</summary>
    public string? PublicKeyPem { get; init; }

    /// <summary>An ordered multi-key trust set. When non-empty it takes precedence over the single
    /// <see cref="PublicKeyPath"/>/<see cref="PublicKeyPem"/> default key. Verification tries every
    /// key in order and reports which one matched.</summary>
    public IReadOnlyList<ModuleTrustKey> Keys { get; init; } = [];

    /// <summary>True when a single key, an embedded PEM or a multi-key set is configured.</summary>
    public bool HasConfiguredKey =>
        Keys.Count > 0
        || !string.IsNullOrWhiteSpace(PublicKeyPath)
        || !string.IsNullOrWhiteSpace(PublicKeyPem);

    /// <summary>The keys in configuration order. A policy without an explicit set resolves its
    /// single default key under the id <c>default</c> (file) or <c>embedded</c> (PEM).</summary>
    public IReadOnlyList<ModuleTrustKey> EffectiveKeys()
    {
        if (Keys.Count > 0)
            return Keys;
        if (!string.IsNullOrWhiteSpace(PublicKeyPath))
            return [ModuleTrustKey.FromPath("default", PublicKeyPath.Trim())];
        if (!string.IsNullOrWhiteSpace(PublicKeyPem))
            return [ModuleTrustKey.FromPem("embedded", PublicKeyPem)];
        return [];
    }

    /// <summary>The settings an installation without any trust configuration gets: existing
    /// unsigned modules load unchanged.</summary>
    public static ModuleTrustPolicy Permissive { get; } = new();

    /// <summary>A deployment-configuration problem the loader must surface as a diagnostic. An
    /// unknown mode is treated as pinned, which is the safe direction.</summary>
    public string? ConfigurationError { get; init; }

    /// <summary>Optional signed revocation list. When configured, the file must exist, verify
    /// against the pinned key and be fresh enough for <see cref="OfflineGraceDays"/>; otherwise
    /// pinned startup refuses modules rather than silently skipping revocation.</summary>
    public string? RevocationPath { get; init; }

    /// <summary>An optional revocation anchor distinct from the module anchor. When null,
    /// revocations verify with the module trust set for backward compatibility.</summary>
    public string? RevocationPublicKeyPath { get; init; }

    /// <summary>An embedded revocation anchor, used when no path is configured.</summary>
    public string? RevocationPublicKeyPem { get; init; }

    /// <summary>One previous revocation anchor kept accepted for a rotation window. It is read from
    /// <c>RL_REVOCATION_PREVIOUS_TRUST_KEY</c>, has no default, and is only consulted alongside the
    /// current anchor(s); removing the configuration ends the window.</summary>
    public string? RevocationPreviousPublicKeyPath { get; init; }

    /// <summary>True when a revocation-specific anchor is configured instead of falling back to the
    /// module trust keys.</summary>
    public bool HasSeparateRevocationAnchor =>
        !string.IsNullOrWhiteSpace(RevocationPublicKeyPath)
        || !string.IsNullOrWhiteSpace(RevocationPublicKeyPem)
        || !string.IsNullOrWhiteSpace(RevocationPreviousPublicKeyPath);

    /// <summary>The revocation anchors in verification order: the current file anchor, the current
    /// embedded anchor, then the previous rotation anchor. An empty list means revocations verify
    /// with the module trust set for backward compatibility.</summary>
    public IReadOnlyList<ModuleTrustKey> EffectiveRevocationKeys()
    {
        var keys = new List<ModuleTrustKey>(3);
        if (!string.IsNullOrWhiteSpace(RevocationPublicKeyPath))
            keys.Add(ModuleTrustKey.FromPath("revocation", RevocationPublicKeyPath.Trim()));
        if (!string.IsNullOrWhiteSpace(RevocationPublicKeyPem))
            keys.Add(ModuleTrustKey.FromPem("revocation-embedded", RevocationPublicKeyPem));
        if (!string.IsNullOrWhiteSpace(RevocationPreviousPublicKeyPath))
        {
            keys.Add(ModuleTrustKey.FromPath(
                "revocation-previous",
                RevocationPreviousPublicKeyPath.Trim()));
        }

        return keys;
    }

    /// <summary>Optional absolute URL for the signed revocation feed. Absent means the official
    /// primary and mirror are used; a local <see cref="RevocationPath"/> still wins. The feed is
    /// fetched only by audit, verify and registry install, never during module load.</summary>
    public string? RevocationsUrl { get; init; }

    /// <summary>How long an expired revocation list stays usable while the host is offline. A
    /// negative value is a configuration error. Defaults to 30 days.</summary>
    public int OfflineGraceDays { get; init; } = 30;

    /// <summary>True when a missing, unreadable or stale revocation list refuses every module
    /// instead of warning. The composition sets it once a revocation cache has ever existed or when
    /// trust is pinned, so an installed module cannot become executable again merely because the
    /// feed is offline and pinned startup never runs without revocation evidence.</summary>
    public bool RequireRevocation { get; init; }

    /// <summary>Reads <c>RL_MODULE_TRUST_MODE</c>, the single <c>RL_MODULE_TRUST_KEY</c>, the
    /// ordered <c>RL_MODULE_TRUST_KEYS</c> set, the revocation anchors
    /// <c>RL_REVOCATION_TRUST_KEY</c>/<c>RL_REVOCATION_PREVIOUS_TRUST_KEY</c> and the revocation
    /// path/URL. A missing mode is permissive; an unknown mode falls back to pinned with a
    /// diagnostic. <paramref name="read"/> exists so tests do not have to mutate the process
    /// environment.</summary>
    public static ModuleTrustPolicy FromEnvironment(Func<string, string?>? read = null)
    {
        read ??= Environment.GetEnvironmentVariable;

        var modeText = read("RL_MODULE_TRUST_MODE");
        string? error = null;
        var mode = ModuleTrustMode.Permissive;
        if (!string.IsNullOrWhiteSpace(modeText))
        {
            mode = modeText.Trim().ToLowerInvariant() switch
            {
                "permissive" => ModuleTrustMode.Permissive,
                "pinned" => ModuleTrustMode.Pinned,
                _ => UnknownMode(modeText.Trim(), ref error),
            };
        }

        var keyPath = read("RL_MODULE_TRUST_KEY");
        keyPath = string.IsNullOrWhiteSpace(keyPath) ? null : keyPath.Trim();
        var keysText = read("RL_MODULE_TRUST_KEYS");
        IReadOnlyList<ModuleTrustKey> keys = string.IsNullOrWhiteSpace(keysText)
            ? []
            : ParseTrustKeys(keysText, ref error);
        // The audit path still reads PublicKeyPath; expose the first configured key there when no
        // single default is set, while the loader verifies the whole ordered set.
        if (keyPath is null && keys.Count > 0)
            keyPath = keys.FirstOrDefault(key => !string.IsNullOrWhiteSpace(key.Path))?.Path;
        var revocationPath = read("RL_MODULE_REVOCATIONS");
        revocationPath = string.IsNullOrWhiteSpace(revocationPath)
            ? null
            : revocationPath.Trim();
        var revocationKeyPath = read("RL_REVOCATION_TRUST_KEY");
        revocationKeyPath = string.IsNullOrWhiteSpace(revocationKeyPath)
            ? null
            : revocationKeyPath.Trim();
        var revocationPreviousKeyPath = read("RL_REVOCATION_PREVIOUS_TRUST_KEY");
        revocationPreviousKeyPath = string.IsNullOrWhiteSpace(revocationPreviousKeyPath)
            ? null
            : revocationPreviousKeyPath.Trim();
        var revocationsUrl = read(ModuleRevocationFeed.UrlVariable);
        revocationsUrl = string.IsNullOrWhiteSpace(revocationsUrl)
            ? null
            : revocationsUrl.Trim();
        var graceText = read("RL_MODULE_REVOCATION_GRACE_DAYS");
        var graceDays = 30;
        if (!string.IsNullOrWhiteSpace(graceText)
            && (!int.TryParse(graceText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out graceDays)
                || graceDays < 0))
        {
            error = (error is null ? string.Empty : error + " ")
                + $"RL_MODULE_REVOCATION_GRACE_DAYS '{graceText.Trim()}' is not a non-negative "
                + "integer; the default 30-day grace is used.";
            graceDays = 30;
        }

        return new ModuleTrustPolicy(mode, keyPath)
        {
            RevocationPublicKeyPath = revocationKeyPath,
            RevocationPreviousPublicKeyPath = revocationPreviousKeyPath,
            Keys = keys,
            ConfigurationError = error,
            RevocationPath = revocationPath,
            RevocationsUrl = revocationsUrl,
            OfflineGraceDays = graceDays,
        };
    }

    /// <summary>Parses <c>RL_MODULE_TRUST_KEYS</c>: <c>id=path</c> entries separated by
    /// <c>;</c> or <c>:</c>. A colon is only a separator when the text after it starts another
    /// <c>id=</c> entry, so a Windows drive path inside a value survives.</summary>
    private static IReadOnlyList<ModuleTrustKey> ParseTrustKeys(string text, ref string? error)
    {
        var keys = new List<ModuleTrustKey>();
        var seenIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in SplitKeyEntries(text))
        {
            var entry = segment.Trim();
            if (entry.Length == 0)
                continue;

            var separator = entry.IndexOf('=');
            if (separator <= 0 || separator == entry.Length - 1)
            {
                AppendKeyError(ref error, $"RL_MODULE_TRUST_KEYS entry '{entry}' is not 'id=path'.");
                continue;
            }

            var id = entry[..separator].Trim();
            var path = entry[(separator + 1)..].Trim();
            if (id.Length == 0 || path.Length == 0)
            {
                AppendKeyError(ref error, $"RL_MODULE_TRUST_KEYS entry '{entry}' has an empty id or path.");
                continue;
            }

            if (!seenIds.Add(id))
            {
                AppendKeyError(ref error, $"RL_MODULE_TRUST_KEYS declares key id '{id}' twice.");
                continue;
            }

            keys.Add(ModuleTrustKey.FromPath(id, path));
        }

        if (keys.Count == 0 && error is null)
            AppendKeyError(ref error, "RL_MODULE_TRUST_KEYS declares no usable 'id=path' entry.");
        return keys;
    }

    private static IEnumerable<string> SplitKeyEntries(string text)
    {
        var start = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (character == ';')
            {
                yield return text[start..index];
                start = index + 1;
                continue;
            }

            if (character != ':')
                continue;

            var rest = text[(index + 1)..].TrimStart();
            var equals = rest.IndexOf('=');
            if (equals <= 0)
                continue;

            var nextId = rest[..equals];
            if (nextId.Any(character => !char.IsAsciiLetterOrDigit(character)
                    && character is not ('-' or '_' or '.')))
            {
                continue;
            }

            yield return text[start..index];
            start = index + 1;
        }

        yield return text[start..];
    }

    private static void AppendKeyError(ref string? error, string message) =>
        error = error is null ? message : error + " " + message;

    private static ModuleTrustMode UnknownMode(string text, ref string? error)
    {
        error = $"RL_MODULE_TRUST_MODE '{text}' is not 'permissive' or 'pinned'; pinned trust is required.";
        return ModuleTrustMode.Pinned;
    }
}

/// <summary>One file named by a signature-version-2 module signature, relative to the module
/// directory. The writer sorts a package's files by ordinal path. <see cref="Bytes"/> is the
/// declared byte size bound by signature version 6; earlier versions leave it null.</summary>
public sealed record ModuleSignedFile(string Path, string Sha256, long? Bytes = null);

/// <summary>The manifest declarations a signature-version-3-or-later signature covers. They are the
/// fields the loader acts on but that the file digests cannot bind: entry point, module kind,
/// distribution, execution mode, host API choices, dependencies and the settings/capabilities a
/// module may read or advertise. Normalization matches the host's own comparison rules so a
/// signature can never accept a declaration the loader would interpret differently.</summary>
public sealed record ModuleSignatureDeclarations(
    int SchemaVersion,
    string? Kind,
    string? Distribution,
    string Assembly,
    string Entry,
    string? Execution,
    int? ContractVersion,
    IReadOnlyList<string> After,
    IReadOnlyList<string> AfterOptional,
    IReadOnlyList<string> Settings,
    IReadOnlyList<string> Capabilities)
{
    /// <summary>The declarative games the manifest contributes, ordered by id in the canonical
    /// text. Absent on manifests without a schema-3 catalog.</summary>
    public IReadOnlyList<ModuleGameContribution> Games { get; init; } = [];

    /// <summary>CLI command roots this module participates in for lazy composition, ordered in the
    /// canonical text. Signature version 3 binds them when present.</summary>
    public IReadOnlyList<string> CommandRoots { get; init; } = [];

    /// <summary>Declared operating systems, sorted in the canonical text. Signature version 5
    /// binds them; earlier versions leave platform restrictions unbound.</summary>
    public IReadOnlyList<string> Platforms { get; init; } = [];

    /// <summary>The normalized dependency graph, ordered by id in the canonical text. Signature
    /// version 4 binds this; earlier versions leave it unbound.</summary>
    public IReadOnlyList<ModuleRequirement> Requires { get; init; } = [];
}

/// <summary>The exact text a module signature covers. Versions 1 through 5 are the line-oriented
/// manifest identity, host metadata and covered files/declarations/dependencies; version 6 is the
/// domain-separated canonical JSON descriptor emitted by
/// <see cref="ModuleDescriptorCanonical"/>. Never the assembly bytes: the digests bind the bytes to
/// the signed text. Pinned trust admits version 4 and later, so a pinned signature always binds
/// the declarations and the dependency graph the loader acts on; the pre-cut host accepts earlier
/// versions until the coordinated Stage 3 cut refuses them.</summary>
public sealed record ModuleSignaturePayload(
    string Id,
    string Version,
    string Sha256,
    int MinHostApi,
    IReadOnlyList<string> Permissions)
{
    /// <summary>The signature version that covers only the entry assembly digest.</summary>
    public const int EntryOnlyVersion = 1;

    /// <summary>The signature version that covers every file in <see cref="Files"/> but not the
    /// manifest declarations. Permissive trust accepts it as file integrity; pinned trust refuses
    /// it and requires <see cref="DependencyGraphVersion"/>.</summary>
    public const int AllFilesVersion = 2;

    /// <summary>The signature version that covers every file and the manifest declarations in
    /// <see cref="Declarations"/>, so changing the entry point, kind, execution mode or settings
    /// without re-signing is refused.</summary>
    public const int ManifestAndFilesVersion = 3;

    /// <summary>The signature version that also covers the normalized dependency graph
    /// (<see cref="ModuleSignatureDeclarations.Requires"/>). Pinned trust admits this version for
    /// manifests without platform restrictions.</summary>
    public const int DependencyGraphVersion = 4;

    /// <summary>The signature version that also covers declared operating-system platforms
    /// (<see cref="ModuleSignatureDeclarations.Platforms"/>). Pinned trust requires this version
    /// when a manifest declares platforms.</summary>
    public const int PlatformsVersion = 5;

    /// <summary>The Stage 3 signature version. It signs domain-separated canonical JSON of the
    /// static descriptor, declarations, dependency graph, limits, package format and every file
    /// digest instead of the line-oriented text formats used through version 5. It aliases the
    /// shared canonical descriptor emitter constant.</summary>
    public const int JsonDescriptorVersion = ModuleDescriptorCanonical.CurrentSignatureVersion;

    /// <summary>The domain-separation prefix for a version-6 canonical descriptor payload.</summary>
    public const string JsonDescriptorDomain = ModuleDescriptorCanonical.SignatureDomain;

    /// <summary>Which canonical text this payload signs. Defaults to the entry-only version so
    /// callers that predate whole-directory signing keep their exact bytes.</summary>
    public int SignatureVersion { get; init; } = EntryOnlyVersion;

    /// <summary>The covered files for <see cref="AllFilesVersion"/> and above. Empty for version
    /// 1.</summary>
    public IReadOnlyList<ModuleSignedFile> Files { get; init; } = [];

    /// <summary>The covered declarations for <see cref="ManifestAndFilesVersion"/> and later.
    /// Null for versions 1 and 2.</summary>
    public ModuleSignatureDeclarations? Declarations { get; init; }

    /// <summary>The publisher namespace bound by the canonical descriptor. Empty when the
    /// publisher is not known to the local manifest signer.</summary>
    public string Publisher { get; init; } = string.Empty;

    /// <summary>The package envelope format bound by the canonical descriptor.</summary>
    public int PackageFormat { get; init; } = ModuleManifest.CurrentPackageFormat;

    /// <summary>Execution targets bound by the canonical descriptor. Null derives the managed
    /// target from the declarations assembly for manifest-based signing.</summary>
    internal IReadOnlyList<ModuleDescriptorTarget>? Targets { get; init; }

    /// <summary>Operation schema references bound by the canonical descriptor.</summary>
    internal IReadOnlyList<ModuleDescriptorSchema>? Schemas { get; init; }

    /// <summary>Static routes bound by the canonical descriptor.</summary>
    internal IReadOnlyList<ModuleDescriptorRoute>? Routes { get; init; }

    /// <summary>Operation exports and their imports/scopes/limits bound by the canonical
    /// descriptor.</summary>
    internal IReadOnlyList<ModuleDescriptorExport>? Exports { get; init; }

    /// <summary>Descriptor resource limits. Null uses the host's standard bounds.</summary>
    internal ModuleDescriptorLimits? Limits { get; init; }

    /// <summary>True when the version binds every file in the module directory.</summary>
    public static bool CoversFiles(int version) => version >= AllFilesVersion;

    /// <summary>The canonical UTF-8 text. Version 1 is
    /// <c>id\nversion\nsha256\nminHostApi\nsorted permissions\n</c>. Version 2 is that same text
    /// with a <c>2\n</c> line appended, then one <c>path\tsha256\n</c> line per file in ordinal path
    /// order. Version 3 appends the declaration lines before the file lines:
    /// schemaVersion, normalized kind, normalized distribution, assembly, entry, normalized
    /// execution, contractVersion (or empty), declared-after order, declared-optional order, sorted
    /// settings and sorted capabilities, then one `game` line per contributed game (id, name,
    /// sorted store ids, executable, roots, tools), then one `commandRoot` line per contributed
    /// command root in ordinal order. Version 4 adds one `requires` line per
    /// normalized dependency (id, range, optional flag) in ordinal id order. Version 5 adds a
    /// `platforms` line with the sorted declared operating systems joined by commas. Version 6 is
    /// the domain-separated canonical JSON descriptor emitted by
    /// <see cref="ModuleDescriptorCanonical"/> and binds the full static descriptor, declarations,
    /// targets, schemas, routes, exports/imports/scopes/limits, package format, and file byte
    /// sizes and digests. Permissions, capability and store lists are sorted ordinally and joined
    /// with commas; an empty set leaves an empty line.</summary>
    public string Canonical()
    {
        if (SignatureVersion >= JsonDescriptorVersion)
            return ModuleDescriptorCanonical.EmitSigned(ToDocument());

        var permissions = JoinSorted(Permissions);
        var identity = string.Create(
            CultureInfo.InvariantCulture,
            $"{Id}\n{Version}\n{Sha256}\n{MinHostApi}\n{permissions}\n");
        if (!CoversFiles(SignatureVersion))
            return identity;

        var builder = new StringBuilder(identity);
        builder.Append(CultureInfo.InvariantCulture, $"{SignatureVersion}\n");
        if (SignatureVersion >= ManifestAndFilesVersion)
        {
            var declarations = Declarations
                ?? throw new InvalidOperationException(
                    $"A signature-version-{SignatureVersion} payload requires its manifest declarations.");
            builder.Append(CultureInfo.InvariantCulture, $"{declarations.SchemaVersion}\n")
                .Append(Normalize(declarations.Kind)).Append('\n')
                .Append(Normalize(declarations.Distribution)).Append('\n')
                .Append(declarations.Assembly).Append('\n')
                .Append(declarations.Entry).Append('\n')
                .Append(Normalize(declarations.Execution ?? ModuleExecution.InProcess))
                .Append('\n')
                .Append(declarations.ContractVersion?.ToString(CultureInfo.InvariantCulture)
                    ?? string.Empty)
                .Append('\n')
                .Append(string.Join(",", declarations.After ?? []))
                .Append('\n')
                .Append(string.Join(",", declarations.AfterOptional ?? []))
                .Append('\n')
                .Append(JoinSorted(declarations.Settings))
                .Append('\n')
                .Append(JoinSorted(declarations.Capabilities))
                .Append('\n');
            foreach (var game in (declarations.Games ?? [])
                         .OrderBy(game => game.Id, StringComparer.Ordinal))
            {
                var stores = string.Join(
                    ",",
                    (game.StoreIds ?? new Dictionary<string, string>())
                        .OrderBy(entry => entry.Key, StringComparer.Ordinal)
                        .Select(entry => entry.Key + "=" + entry.Value));
                builder.Append("game\t")
                    .Append(game.Id).Append('\t')
                    .Append(game.Name).Append('\t')
                    .Append(stores).Append('\t')
                    .Append(game.Executable ?? string.Empty).Append('\t')
                    .Append(string.Join(",", game.Roots ?? [])).Append('\t')
                    .Append(string.Join(",", game.Tools ?? [])).Append('\n');
            }
            foreach (var root in (declarations.CommandRoots ?? [])
                         .Distinct(StringComparer.Ordinal)
                         .OrderBy(root => root, StringComparer.Ordinal))
            {
                builder.Append("commandRoot\t").Append(root).Append('\n');
            }

            if (SignatureVersion >= DependencyGraphVersion)
            {
                foreach (var requirement in (declarations.Requires ?? [])
                             .OrderBy(requirement => requirement.Id, StringComparer.Ordinal))
                {
                    builder.Append("requires\t")
                        .Append(requirement.Id).Append('\t')
                        .Append(string.IsNullOrWhiteSpace(requirement.Range)
                            ? "*"
                            : requirement.Range.Trim())
                        .Append('\t')
                        .Append(requirement.Optional ? "1" : "0")
                        .Append('\n');
                }
            }

            if (SignatureVersion >= PlatformsVersion)
            {
                builder.Append("platforms\t")
                    .Append(JoinSorted(declarations.Platforms))
                    .Append('\n');
            }
        }

        foreach (var file in (Files ?? []).OrderBy(file => file.Path, StringComparer.Ordinal))
        {
            builder.Append(file.Path)
                .Append('\t')
                .Append(file.Sha256)
                .Append('\n');
        }

        return builder.ToString();
    }

    internal ModuleDescriptorDocument ToDocument()
    {
        if (Declarations is null)
        {
            throw new InvalidOperationException(
                $"A signature-version-{SignatureVersion} payload requires its manifest declarations.");
        }
        var declarations = Declarations;
        var files = (Files ?? []).Select(file =>
        {
            if (file is null)
                throw new InvalidOperationException("A descriptor signature payload contains a null file.");
            if (file.Bytes is null)
            {
                throw new InvalidOperationException(
                    $"A signature-version-{JsonDescriptorVersion} payload requires the byte size of file '{file.Path}'.");
            }
            return new ModuleDescriptorFile(file.Path, file.Bytes.Value, file.Sha256);
        }).ToArray();
        var normalized = new ModuleDescriptorDeclarations(
            declarations.SchemaVersion,
            declarations.Kind,
            declarations.Distribution,
            declarations.Assembly,
            declarations.Entry,
            declarations.Execution,
            declarations.ContractVersion,
            declarations.After ?? [],
            declarations.AfterOptional ?? [],
            declarations.Settings ?? [],
            declarations.Capabilities ?? [],
            declarations.Platforms ?? [],
            (declarations.Requires ?? [])
                .Select(requirement =>
                {
                    if (requirement is null)
                    {
                        throw new InvalidOperationException(
                            "A descriptor signature payload contains a null requirement.");
                    }
                    return new ModuleDescriptorRequirement(
                        requirement.Id,
                        requirement.Range,
                        requirement.Optional);
                })
                .ToArray(),
            (declarations.Games ?? [])
                .Select(game =>
                {
                    if (game is null)
                    {
                        throw new InvalidOperationException(
                            "A descriptor signature payload contains a null game.");
                    }
                    return new ModuleDescriptorGame(
                        game.Id,
                        game.Name,
                        game.StoreIds,
                        game.Executable,
                        game.Roots,
                        game.Tools);
                })
                .ToArray(),
            declarations.CommandRoots ?? []);
        return new ModuleDescriptorDocument(
            Publisher,
            Id,
            Version,
            Sha256,
            MinHostApi,
            SignatureVersion,
            PackageFormat,
            Permissions ?? [],
            normalized,
            Targets ?? (!string.IsNullOrEmpty(normalized.Assembly)
                ? [new ModuleDescriptorTarget("managed", normalized.Assembly)]
                : []),
            Schemas ?? [],
            Routes ?? [],
            Exports ?? [],
            Limits ?? ModuleDescriptorCanonical.DefaultLimits,
            files);
    }

    /// <summary>The canonical text encoded as UTF-8, ready for signing or verification.</summary>
    public byte[] CanonicalBytes() => Encoding.UTF8.GetBytes(Canonical());

    private static string Normalize(string? value) =>
        string.IsNullOrWhiteSpace(value) ? string.Empty : value.Trim().ToLowerInvariant();

    private static string JoinSorted(IReadOnlyList<string>? values) =>
        string.Join(
            ",",
            (values ?? []).OrderBy(value => value, StringComparer.Ordinal));
}

/// <summary>The trust evidence or the refusal reason for one manifest. When a signature matched,
/// <see cref="SignerId"/> names the configured key and <see cref="SignerSha256"/> is its stable
/// fingerprint; both are null for an unsigned or digest-only manifest.</summary>
public sealed record ModuleTrustCheck(string? Error, ModuleVerification Verification)
{
    /// <summary>The configured key id whose signature matched, or null.</summary>
    public string? SignerId { get; init; }

    /// <summary>The matching key's SubjectPublicKeyInfo SHA-256, or null.</summary>
    public string? SignerSha256 { get; init; }
}

/// <summary>Digest and public-key signature verification for module assemblies. Verification only:
/// private keys never enter the launcher.</summary>
public static class ModuleTrustVerifier
{
    /// <summary>The one signature algorithm a manifest may name.</summary>
    public const string SignatureAlgorithm = "ecdsa-p256-sha256";

    /// <summary>The lowercase hexadecimal SHA-256 of an assembly file.</summary>
    public static string ComputeSha256(string assemblyPath)
    {
        using var stream = RegularFile.OpenRead(assemblyPath);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }

    /// <summary>Checks an assembly file against a manifest's declared digest. Returns null on a
    /// match, otherwise a human-readable diagnostic.</summary>
    public static string? VerifyDigest(string assemblyPath, string? expectedSha256) =>
        VerifyDigest(assemblyPath, expectedSha256, knownActualSha256: null);

    private static string? VerifyDigest(
        string assemblyPath,
        string? expectedSha256,
        string? knownActualSha256)
    {
        var expected = expectedSha256?.Trim() ?? string.Empty;
        if (!IsHexDigest(expected))
            return $"declared sha256 '{expected}' is not a 64-character hex digest.";

        string actual;
        if (knownActualSha256 is not null)
        {
            actual = knownActualSha256;
        }
        else
        {
            try
            {
                actual = ComputeSha256(assemblyPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"assembly '{assemblyPath}' could not be read for its digest: {exception.Message}";
            }
        }

        return DigestsEqual(expected, actual)
            ? null
            : $"assembly digest mismatch: manifest declares {expected.ToLowerInvariant()}, "
                + $"file is {actual}.";
    }

    /// <summary>Loads the first trust key a policy names. Existing single-key callers (audit,
    /// revocation) keep this shape; the loader uses <see cref="LoadPolicyKeys"/> so an ordered set
    /// is verified in full.</summary>
    public static ECDsa? LoadPolicyKey(ModuleTrustPolicy policy, out string? error)
    {
        var keys = policy.EffectiveKeys();
        if (keys.Count == 0)
        {
            error = "no module trust public key is configured (RL_MODULE_TRUST_KEY).";
            return null;
        }

        return LoadKey(keys[0], out error);
    }

    /// <summary>Loads every configured key in order. A bad key is reported but does not hide the
    /// usable keys; pinned admission still refuses when the set ends up empty.</summary>
    public static ModuleTrustKeySet LoadPolicyKeys(ModuleTrustPolicy policy, out string? error)
    {
        var configured = policy.EffectiveKeys();
        if (configured.Count == 0)
        {
            error = "no module trust public key is configured (RL_MODULE_TRUST_KEY).";
            return ModuleTrustKeySet.Empty;
        }

        var materials = new List<ModuleTrustKeyMaterial>(configured.Count);
        var errors = new List<string>();
        foreach (var key in configured)
        {
            var loaded = LoadKey(key, out var keyError);
            if (loaded is null)
            {
                errors.Add($"trust key '{key.Id}': {keyError}");
                continue;
            }

            materials.Add(new ModuleTrustKeyMaterial(
                key.Id,
                loaded,
                ComputeSignerHash(loaded)));
        }

        error = errors.Count == 0 ? null : string.Join(" ", errors);
        return new ModuleTrustKeySet(materials, error);
    }

    /// <summary>Loads the revocation-specific anchors: the current anchor(s) then the previous
    /// anchor kept for a rotation window. An empty set with no error means no separate anchor is
    /// configured and the caller must fall back to the module trust keys. If any explicitly
    /// configured anchor cannot be read, the result carries an error and no keys, so the revocation
    /// document fails closed instead of being accepted by whichever anchor happened to load.</summary>
    public static ModuleTrustKeySet LoadRevocationKeys(ModuleTrustPolicy policy, out string? error)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var configured = policy.EffectiveRevocationKeys();
        if (configured.Count == 0)
        {
            error = null;
            return ModuleTrustKeySet.Empty;
        }

        var materials = new List<ModuleTrustKeyMaterial>(configured.Count);
        var errors = new List<string>();
        foreach (var key in configured)
        {
            var loaded = LoadKey(key, out var keyError);
            if (loaded is null)
            {
                errors.Add($"revocation trust key '{key.Id}': {keyError}");
                continue;
            }

            materials.Add(new ModuleTrustKeyMaterial(
                key.Id,
                loaded,
                ComputeSignerHash(loaded)));
        }

        if (errors.Count > 0)
        {
            foreach (var material in materials)
                material.Dispose();
            error = string.Join(" ", errors);
            return new ModuleTrustKeySet([], error);
        }

        error = null;
        return new ModuleTrustKeySet(materials, null);
    }

    /// <summary>Loads one configured key: its PEM file wins over an embedded PEM.</summary>
    private static ECDsa? LoadKey(ModuleTrustKey key, out string? error)
    {
        if (!string.IsNullOrWhiteSpace(key.Path))
        {
            return TryLoadPublicKey(key.Path, out var fileKey, out error)
                ? fileKey
                : null;
        }

        if (!string.IsNullOrWhiteSpace(key.Pem))
        {
            return TryImportPublicKey(key.Pem, out var embeddedKey, out error)
                ? embeddedKey
                : null;
        }

        error = $"module trust key '{key.Id}' carries neither a path nor a PEM.";
        return null;
    }

    /// <summary>The stable lowercase SHA-256 of a key's SubjectPublicKeyInfo.</summary>
    public static string ComputeSignerHash(ECDsa key) =>
        Convert.ToHexStringLower(SHA256.HashData(key.ExportSubjectPublicKeyInfo()));

    /// <summary>Loads a public-key PEM from disk. A private-key PEM is refused: the launcher never
    /// needs signing material.</summary>
    public static bool TryLoadPublicKey(
        string? path,
        out ECDsa? key,
        out string? error)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "No module trust public key path is configured.";
            return false;
        }

        string pem;
        try
        {
            pem = RegularFile.ReadAllText(path);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException
            or System.Security.SecurityException)
        {
            error = $"Module trust public key '{path}' could not be read: {exception.Message}";
            return false;
        }

        return TryImportPublicKey(pem, out key, out error);
    }

    /// <summary>Imports an ECDSA P-256 public key from a PEM string.</summary>
    public static bool TryImportPublicKey(string? pem, out ECDsa? key, out string? error)
    {
        key = null;
        if (string.IsNullOrWhiteSpace(pem))
        {
            error = "Module trust public key PEM is empty.";
            return false;
        }

        if (pem.Contains("PRIVATE KEY", StringComparison.Ordinal))
        {
            error = "Module trust key must be a public-key PEM; private keys are refused.";
            return false;
        }

        var candidate = ECDsa.Create();
        try
        {
            candidate.ImportFromPem(pem);
            var keySize = candidate.KeySize;
            if (keySize != 256)
            {
                candidate.Dispose();
                error = $"Module trust key is ECDSA P-{keySize}; signatures require P-256.";
                return false;
            }

            key = candidate;
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or CryptographicException)
        {
            candidate.Dispose();
            error = $"Module trust public key PEM could not be loaded: {exception.Message}";
            return false;
        }
    }

    /// <summary>Verifies a base64 ECDSA P-256/SHA-256 signature over the canonical payload. The
    /// primary encoding is IEEE P1363 (r||s); a DER sequence is accepted for open-ssl tooling.
    /// Returns null when the signature matches.</summary>
    public static string? VerifySignature(
        ECDsa key,
        ModuleSignaturePayload payload,
        string? signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(payload);
        byte[] canonical;
        try
        {
            canonical = payload.CanonicalBytes();
        }
        catch (InvalidOperationException exception)
        {
            return $"canonical signature payload is invalid: {exception.Message}";
        }
        return VerifySignature(key, canonical, signatureBase64);
    }

    /// <summary>Verifies a detached signature over arbitrary canonical bytes. Used by signed
    /// metadata such as the module revocation list; the same encodings the manifest accepts are
    /// accepted here.</summary>
    public static string? VerifySignature(
        ECDsa key,
        byte[] data,
        string? signatureBase64)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(data);

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(signatureBase64?.Trim() ?? string.Empty);
        }
        catch (FormatException)
        {
            return "signature is not valid base64.";
        }

        if (signature.Length == 0)
            return "signature is empty.";

        if (Verify(key, data, signature, DSASignatureFormat.IeeeP1363FixedFieldConcatenation)
            || Verify(key, data, signature, DSASignatureFormat.Rfc3279DerSequence))
        {
            return null;
        }

        return "signature does not match the signed manifest payload.";
    }

    /// <summary>Applies the deployment trust policy to one manifest without loading its assembly.
    /// The loader and the installed-module audit share this check so a signature cannot pass one
    /// surface and fail the other. <paramref name="moduleDirectory"/> is the module's own directory:
    /// signature version 2 verifies every listed file and refuses any unlisted regular file there.
    /// Pinned trust admits only signature version 4, which additionally binds
    /// <paramref name="declarations"/> and their normalized dependency graph; a version-3
    /// signature under pinned trust is refused even when its files and declarations are intact.</summary>
    public static ModuleTrustCheck VerifyManifest(
        string id,
        string version,
        string assembly,
        string? sha256,
        string? signature,
        string? signatureAlgorithm,
        int minHostApi,
        IReadOnlyList<string>? permissions,
        string moduleDirectory,
        ModuleTrustPolicy policy,
        ECDsa? key,
        string? keyError,
        int signatureVersion = ModuleSignaturePayload.EntryOnlyVersion,
        IReadOnlyList<ModuleSignedFile>? files = null,
        ModuleRevocationList? revocations = null,
        IReadOnlyList<ModuleTrustKeyMaterial>? keys = null,
        ModuleSignatureDeclarations? declarations = null,
        int packageFormat = ModuleManifest.CurrentPackageFormat)
    {
        string? signerId = null;
        string? signerSha256 = null;
        if (signatureVersion is < ModuleSignaturePayload.EntryOnlyVersion
            or > ModuleSignaturePayload.JsonDescriptorVersion)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion}; supported versions are "
                + $"{ModuleSignaturePayload.EntryOnlyVersion} through "
                + $"{ModuleSignaturePayload.JsonDescriptorVersion}.",
                ModuleVerification.Unsigned);
        }

        var assemblyPath = Path.Combine(moduleDirectory, assembly);
        if (HasMultipleLinks(assemblyPath))
            return new ModuleTrustCheck(
                $"Module '{id}' entry assembly '{assembly}' is hard-linked; a module must contain "
                + "its own bytes rather than an inode shared with another path.",
                ModuleVerification.Unsigned);

        var allFiles = ModuleSignaturePayload.CoversFiles(signatureVersion);
        var signedFiles = files ?? [];
        if (!allFiles && files is not null)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares a files list but signature version "
                + $"{ModuleSignaturePayload.EntryOnlyVersion} signs only the entry assembly.",
                ModuleVerification.Unsigned);
        }

        if (allFiles && signedFiles.Count == 0)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion} "
                + "but no files list.",
                ModuleVerification.Unsigned);
        }

        if (signatureVersion >= ModuleSignaturePayload.JsonDescriptorVersion
            && signedFiles.Any(file => file is null || file.Bytes is null))
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion} but a file does not "
                + "declare its byte size; signature version 6 binds every file size.",
                ModuleVerification.Unsigned);
        }

        if (signatureVersion >= ModuleSignaturePayload.ManifestAndFilesVersion
            && declarations is null)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion} but no manifest "
                + "declarations.",
                ModuleVerification.Unsigned);
        }

        if (allFiles && signedFiles.Any(file => file is null))
        {
            return new ModuleTrustCheck(
                $"Module '{id}' files list contains a null entry.",
                ModuleVerification.Unsigned);
        }

        var digest = sha256?.Trim();
        var signatureText = signature?.Trim();
        var hasDigest = !string.IsNullOrEmpty(digest);
        var hasSignature = !string.IsNullOrEmpty(signatureText);

        if (policy.Mode == ModuleTrustMode.Pinned && (!hasDigest || !hasSignature))
            return new ModuleTrustCheck(
                $"Module '{id}' is not signed; pinned trust requires sha256 and signature.",
                ModuleVerification.Unsigned);

        if (hasSignature && !hasDigest)
            return new ModuleTrustCheck(
                $"Module '{id}' carries a signature but no sha256 digest.",
                ModuleVerification.Unsigned);

        if (policy.Mode == ModuleTrustMode.Pinned
            && signatureVersion < ModuleSignaturePayload.DependencyGraphVersion)
        {
            var missingBinding = signatureVersion == ModuleSignaturePayload.EntryOnlyVersion
                ? $"version {ModuleSignaturePayload.EntryOnlyVersion} signs only the entry assembly "
                    + "and cannot bind sibling files."
                : signatureVersion == ModuleSignaturePayload.AllFilesVersion
                    ? $"version {ModuleSignaturePayload.AllFilesVersion} signs every file but not the "
                        + "manifest declarations or dependency graph the loader acts on (entry, kind, "
                        + "distribution, execution, settings, capabilities, dependencies and "
                        + "contributed games), so those declarations could be edited without "
                        + "invalidating the signature."
                    : $"version {ModuleSignaturePayload.ManifestAndFilesVersion} binds the declarations "
                        + "but not the normalized dependency graph, so a requires range could be "
                        + "edited without invalidating the signature.";
            return new ModuleTrustCheck(
                $"Module '{id}' declares signature version {signatureVersion}; pinned trust requires "
                + $"signature version {ModuleSignaturePayload.DependencyGraphVersion}. "
                + missingBinding
                + $" Re-sign the manifest with signatureVersion "
                + $"{ModuleSignaturePayload.DependencyGraphVersion}.",
                ModuleVerification.Unsigned);
        }

        if (policy.Mode == ModuleTrustMode.Pinned
            && signatureVersion < ModuleSignaturePayload.PlatformsVersion
            && declarations?.Platforms is { Count: > 0 })
        {
            return new ModuleTrustCheck(
                $"Module '{id}' declares platform restrictions but signature version "
                + $"{signatureVersion} does not bind them; pinned trust requires signature version "
                + $"{ModuleSignaturePayload.PlatformsVersion}. Re-sign the manifest with "
                + $"signatureVersion {ModuleSignaturePayload.PlatformsVersion}.",
                ModuleVerification.Unsigned);
        }

        if (hasSignature)
        {
            using var keyScope = ResolveVerificationKeys(policy, key, keys, keyError);
            if (!string.Equals(
                    signatureAlgorithm,
                    SignatureAlgorithm,
                    StringComparison.OrdinalIgnoreCase))
            {
                return new ModuleTrustCheck(
                    $"Module '{id}' declares signature algorithm '{signatureAlgorithm}'; this host "
                    + $"speaks '{SignatureAlgorithm}'.",
                    ModuleVerification.Unsigned);
            }

            if (keyScope.Keys.Count == 0)
            {
                return new ModuleTrustCheck(
                    $"Module '{id}' is signed but its signature cannot be verified: "
                    + (keyScope.Error ?? "no module trust public key is configured."),
                    ModuleVerification.Unsigned);
            }

            var payload = new ModuleSignaturePayload(
                id, version, digest!, minHostApi, permissions ?? [])
            {
                SignatureVersion = signatureVersion,
                PackageFormat = packageFormat,
                Files = allFiles ? [.. signedFiles] : [],
                Declarations = signatureVersion >= ModuleSignaturePayload.ManifestAndFilesVersion
                    ? declarations
                    : null,
            };
            string? signatureError = null;
            foreach (var candidate in keyScope.Keys)
            {
                signatureError = VerifySignature(candidate.Key, payload, signatureText);
                if (signatureError is null)
                {
                    signerId = candidate.Id;
                    signerSha256 = candidate.Sha256;
                    break;
                }
            }

            if (signatureError is not null)
            {
                var detail = keyScope.Keys.Count == 1
                    ? $"Module '{id}' signature is invalid: {signatureError}"
                    : $"Module '{id}' signature does not match any of the "
                        + $"{keyScope.Keys.Count} configured trust keys: {signatureError}";
                return new ModuleTrustCheck(detail, ModuleVerification.Unsigned);
            }
        }

        string? entryDigest = null;
        if (allFiles)
        {
            // A whole-directory signature already hashes the entry assembly while checking the
            // listed files; keep that digest for the manifest-level check instead of hashing it a
            // second time. Version 1 and unsigned manifests still go through VerifyDigest alone.
            var filesError = VerifySignedFiles(
                moduleDirectory,
                assembly,
                signedFiles,
                signatureVersion,
                out entryDigest);
            if (filesError is not null)
                return new ModuleTrustCheck($"Module '{id}' {filesError}", ModuleVerification.Unsigned);
        }

        if (hasDigest)
        {
            var digestError = VerifyDigest(
                Path.Combine(moduleDirectory, assembly),
                digest,
                entryDigest);
            if (digestError is not null)
                return new ModuleTrustCheck(
                    $"Module '{id}' {digestError}",
                    ModuleVerification.Unsigned);
        }

        if (revocations?.Match(id, version, digest) is { } revocation)
        {
            return new ModuleTrustCheck(
                $"Module '{id}' version '{version}' {revocation}.",
                ModuleVerification.Revoked);
        }

        if (revocations is not null
            && !hasDigest
            && NeedsActualDigestForRevocation(revocations, id, version))
        {
            string actualDigest;
            if (entryDigest is not null)
            {
                actualDigest = entryDigest;
            }
            else
            {
                try
                {
                    actualDigest = ComputeSha256(Path.Combine(moduleDirectory, assembly));
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return new ModuleTrustCheck(
                        $"Module '{id}' assembly '{assembly}' could not be read for its revocation "
                        + $"check: {exception.Message}",
                        ModuleVerification.Unsigned);
                }
            }

            if (revocations.Match(id, version, actualDigest) is { } actualRevocation)
            {
                return new ModuleTrustCheck(
                    $"Module '{id}' version '{version}' {actualRevocation}.",
                    ModuleVerification.Revoked);
            }
        }

        return new ModuleTrustCheck(
            null,
            hasSignature
                ? allFiles
                    ? ModuleVerification.Signed
                    : ModuleVerification.SignedEntryOnly
                : hasDigest
                    ? ModuleVerification.DigestOnly
                    : ModuleVerification.Unsigned)
        {
            SignerId = signerId,
            SignerSha256 = signerSha256,
        };
    }

    /// <summary>True when the revocation list carries a digest-selective entry that could match
    /// this id and version, so an undeclared manifest digest still has to be checked against the
    /// bytes on disk.</summary>
    private static bool NeedsActualDigestForRevocation(
        ModuleRevocationList revocations,
        string id,
        string version) =>
        (revocations.Document.Revoked ?? []).Any(entry =>
            !string.IsNullOrWhiteSpace(entry.Sha256)
            && string.Equals(entry.Id, id, StringComparison.Ordinal)
            && (string.IsNullOrWhiteSpace(entry.Version)
                || string.Equals(entry.Version, version, StringComparison.Ordinal)));

    /// <summary>The ordered keys a manifest check may verify against. An explicit resolved set
    /// wins; otherwise a multi-key policy is loaded here so the audit path sees every key without
    /// changing its call shape. A single already-loaded key stays caller-owned.</summary>
    private static VerificationKeyScope ResolveVerificationKeys(
        ModuleTrustPolicy policy,
        ECDsa? key,
        IReadOnlyList<ModuleTrustKeyMaterial>? keys,
        string? keyError)
    {
        if (keys is { Count: > 0 })
        {
            return new VerificationKeyScope(
                [.. keys.Select(material => (
                    (string?)material.Id, material.Key, (string?)material.Sha256))],
                null,
                keyError);
        }

        if (policy.Keys.Count > 0)
        {
            var owned = LoadPolicyKeys(policy, out var loadError);
            return new VerificationKeyScope(
                [.. owned.Keys.Select(material => (
                    (string?)material.Id, material.Key, (string?)material.Sha256))],
                owned,
                keyError ?? loadError);
        }

        if (key is not null)
        {
            return new VerificationKeyScope(
                [(null, key, (string?)ComputeSignerHash(key))],
                null,
                keyError);
        }

        return new VerificationKeyScope([], null, keyError);
    }

    private sealed class VerificationKeyScope(
        IReadOnlyList<(string? Id, ECDsa Key, string? Sha256)> keys,
        ModuleTrustKeySet? owned,
        string? error) : IDisposable
    {
        public IReadOnlyList<(string? Id, ECDsa Key, string? Sha256)> Keys { get; } = keys;

        public string? Error { get; } = error;

        public void Dispose() => owned?.Dispose();
    }

    /// <summary>Reads and verifies a revocation list against every configured key in order. The
    /// first matching key wins; when none matches the last verification diagnostic is reported.</summary>
    public static ModuleRevocationList? LoadRevocation(
        string path,
        IReadOnlyList<ModuleTrustKeyMaterial> keys,
        string? keyError,
        TimeSpan offlineGrace,
        DateTimeOffset now,
        out string? error)
    {
        if (keys.Count == 0)
        {
            return ModuleRevocationList.Load(path, null, keyError, offlineGrace, now, out error);
        }

        ModuleRevocationList? list = null;
        string? lastError = null;
        foreach (var key in keys)
        {
            list = ModuleRevocationList.Load(
                path,
                key.Key,
                keyError,
                offlineGrace,
                now,
                out lastError);
            if (list is not null)
            {
                error = null;
                return list;
            }
        }

        error = lastError ?? $"Module revocation list '{path}' signature does not match any "
            + "configured trust key.";
        return null;
    }

    /// <summary>Whether a regular file has more than one directory entry. A hard link does not
    /// give a module its own bytes: another path can rewrite the inode after the digest check, and
    /// an unlisted inode could carry sensitive content into a signed directory. Linux statx reads
    /// the link count without following the path; other platforms keep their existing checks.</summary>
    private static bool HasMultipleLinks(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var handle = File.OpenHandle(
                    path, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);
                return GetFileInformationByHandle(handle, out var information)
                    && information.NumberOfLinks > 1;
            }
            catch (Exception exception) when (exception is IOException
                or UnauthorizedAccessException)
            {
                return false; // the existing file checks report the real failure
            }
        }

        if (!OperatingSystem.IsLinux())
            return false;
        try
        {
            var buffer = new byte[256];
            if (Statx(ATFdcwd, path, ATSymlinkNoFollow, StatxNlink, buffer) != 0)
                return false; // unreadable/missing is reported by the existing file checks
            return BitConverter.ToUInt32(buffer, 16) > 1;
        }
        catch (Exception exception) when (exception is DllNotFoundException
            or EntryPointNotFoundException)
        {
            return false;
        }
    }

    private const int ATFdcwd = -100;
    private const int ATSymlinkNoFollow = 0x100;
    private const uint StatxNlink = 0x4;

    [DllImport("libc", SetLastError = true, EntryPoint = "statx")]
    private static extern int Statx(
        int dirfd, string pathname, int flags, uint mask, [Out] byte[] buffer);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(
        Microsoft.Win32.SafeHandles.SafeFileHandle handle,
        out ByHandleFileInformation information);

    [StructLayout(LayoutKind.Sequential)]
    private struct ByHandleFileInformation
    {
        public uint FileAttributes;
        public uint CreationTimeLow;
        public uint CreationTimeHigh;
        public uint LastAccessTimeLow;
        public uint LastAccessTimeHigh;
        public uint LastWriteTimeLow;
        public uint LastWriteTimeHigh;
        public uint VolumeSerialNumber;
        public uint FileSizeHigh;
        public uint FileSizeLow;
        public uint NumberOfLinks;
        public uint FileIndexHigh;
        public uint FileIndexLow;
    }

    /// <summary>Whole-directory guarantees for signature version 2: the entry assembly is listed,
    /// every regular file under the module directory other than <c>module.json</c> is listed, and
    /// every listed file is a regular file inside the module directory whose bytes match the
    /// declared digest. Symlinks and other reparse points are skipped while enumerating and
    /// refused when a manifest lists one.</summary>
    private static string? VerifySignedFiles(
        string moduleDirectory,
        string assembly,
        IReadOnlyList<ModuleSignedFile> files,
        int signatureVersion,
        out string? entryDigest)
    {
        entryDigest = null;
        if (!files.Any(file => file is not null
                && string.Equals(file.Path, assembly, StringComparison.Ordinal)))
        {
            return $"files list does not include its entry assembly '{assembly}'.";
        }

        var listed = new HashSet<string>(
            files.Select(file => file?.Path ?? string.Empty),
            StringComparer.Ordinal);

        // Walk the directory physically instead of letting EnumerationOptions skip reparse points:
        // skipping a symlinked subdirectory hides every unlisted file below it, while a listed file
        // under that link is still hashed through it. A signature version 2/3 claim is about bytes
        // physically inside the module directory, so the first link is a refusal.
        var onDisk = new List<string>();
        var pending = new Stack<string>();
        pending.Push(Path.GetFullPath(moduleDirectory));
        try
        {
            while (pending.Count > 0)
            {
                var directory = pending.Pop();
                foreach (var entry in Directory.EnumerateFileSystemEntries(directory))
                {
                    var attributes = File.GetAttributes(entry);
                    var isDirectory = attributes.HasFlag(FileAttributes.Directory);
                    FileSystemInfo info = isDirectory
                        ? new DirectoryInfo(entry)
                        : new FileInfo(entry);
                    if (info.LinkTarget is not null
                        || attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        var relativeLink = Path
                            .GetRelativePath(moduleDirectory, entry)
                            .Replace('\\', '/');
                        return $"module directory contains a symbolic link or reparse point at "
                            + $"'{relativeLink}'.";
                    }

                    if (isDirectory)
                    {
                        pending.Push(entry);
                        continue;
                    }

                    var relative = Path
                        .GetRelativePath(moduleDirectory, entry)
                        .Replace('\\', '/');
                    if (HasMultipleLinks(entry))
                        return $"module file '{relative}' is hard-linked; a signed module must "
                            + "contain its own bytes rather than an inode shared with another path.";
                    if (!string.Equals(relative, "module.json", StringComparison.Ordinal))
                        onDisk.Add(relative);
                }
            }
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException)
        {
            return $"module directory could not be listed for its files: {exception.Message}";
        }

        var onDiskSet = new HashSet<string>(onDisk, StringComparer.Ordinal);

        foreach (var path in onDisk)
        {
            if (!listed.Contains(path))
                return $"file '{path}' in the module directory is not listed in the signed files.";
        }

        foreach (var file in files)
        {
            if (file is null)
                return "files list contains a null entry.";
            var path = file.Path ?? string.Empty;
            if (!IsSafeRelativePath(path))
                return $"file '{path}' is not a relative path without '..', an absolute root, a "
                    + "backslash, a drive/stream separator or NUL.";

            var declared = file.Sha256?.Trim() ?? string.Empty;
            if (!IsHexDigest(declared))
                return $"file '{path}' declares sha256 '{file.Sha256}', not a 64-character hex digest.";

            if (!TryResolveInside(moduleDirectory, path, out var fullPath))
                return $"file '{path}' resolves outside the module directory.";

            FileAttributes attributes;
            try
            {
                if (!File.Exists(fullPath))
                    return $"file '{path}' is missing.";
                attributes = File.GetAttributes(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"file '{path}' could not be inspected: {exception.Message}";
            }

            if (attributes.HasFlag(FileAttributes.Directory)
                || attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                return $"file '{path}' is not a regular file.";
            }

            if (!onDiskSet.Contains(path))
                return $"file '{path}' is not a regular file physically inside the module directory.";

            if (signatureVersion >= ModuleSignaturePayload.JsonDescriptorVersion
                && file.Bytes is null)
            {
                return $"file '{path}' does not declare its byte size for signature version "
                    + $"{signatureVersion}.";
            }
            if (file.Bytes is { } declaredBytes)
            {
                long actualBytes;
                try
                {
                    actualBytes = new FileInfo(fullPath).Length;
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    return $"file '{path}' could not be measured: {exception.Message}";
                }
                if (declaredBytes != actualBytes)
                {
                    return $"file '{path}' size mismatch: manifest declares {declaredBytes}, "
                        + $"file is {actualBytes}.";
                }
            }

            string actual;
            try
            {
                actual = ComputeSha256(fullPath);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return $"file '{path}' could not be read for its digest: {exception.Message}";
            }

            if (string.Equals(path, assembly, StringComparison.Ordinal))
                entryDigest = actual;

            if (!DigestsEqual(declared, actual))
                return $"file '{path}' digest mismatch: manifest declares {declared}, file is {actual}.";
        }

        return null;
    }

    private static bool IsSafeRelativePath(string path)
    {
        if (string.IsNullOrEmpty(path)
            || path.Contains('\0')
            || path.Contains('\\')
            || path.Contains(':')
            || path.Any(char.IsControl))
        {
            return false;
        }

        if (path[0] == '/' || Path.IsPathRooted(path))
            return false;

        foreach (var segment in path.Split('/'))
        {
            if (segment.Length == 0 || segment is "." or "..")
                return false;
        }

        return true;
    }

    private static bool TryResolveInside(string moduleDirectory, string relativePath, out string fullPath)
    {
        fullPath = string.Empty;
        string root;
        try
        {
            root = Path.GetFullPath(moduleDirectory);
            var prefix = root.EndsWith(Path.DirectorySeparatorChar)
                ? root
                : root + Path.DirectorySeparatorChar;
            var candidate = Path.GetFullPath(Path.Combine(root, relativePath));
            if (!candidate.StartsWith(prefix, StringComparison.Ordinal))
                return false;
            fullPath = candidate;
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            return false;
        }
    }

    private static bool IsHexDigest(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);

    private static bool DigestsEqual(string expected, string actual) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.ASCII.GetBytes(expected.ToLowerInvariant()),
            Encoding.ASCII.GetBytes(actual));

    private static bool Verify(
        ECDsa key,
        byte[] data,
        byte[] signature,
        DSASignatureFormat format)
    {
        try
        {
            return key.VerifyData(data, signature, HashAlgorithmName.SHA256, format);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }
}
