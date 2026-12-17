using System.Buffers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Modules;
using Re.Platform.Local;
using Re.Product;
using Respect.CommandLine;

namespace Re.LauncherHost;

/// <summary>The outcome of reading one host-owned static snapshot. A valid document with a
/// mismatched compatibility context is distinct from a missing or corrupt file so a caller can
/// choose active fallback instead of minimal help.</summary>
internal enum SnapshotReadStatus
{
    Loaded,
    Missing,
    Corrupt,
    Incompatible,
}

/// <summary>The one bounded, atomically written host store for passive read models. Every snapshot
/// lives under <c>catalog/v1/read-models</c> (or the release seed at <c>catalog/v1</c>), outside
/// product.db and module roots, carries the shared compatibility context and is validated through
/// <see cref="ReadModelCompatibilityRules"/>. The settings read path (stored trust mode) shares the
/// same catalog state and never opens the product store.</summary>
internal sealed class StaticReadModelStore
{
    internal const string CommandSurfaceFileName = "command-surface.json";
    internal const int CommandSurfaceSchemaVersion = 3;
    internal const int MaximumCommands = 8192;
    internal const int MaximumGroups = 2048;
    internal const int MaximumGameRoots = 2048;
    internal const int MaximumParamsPerCommand = 512;
    internal const int MaximumExamplesPerCommand = 256;
    internal const int MaximumListItems = 512;
    internal const int MaximumShortStringLength = 512;
    internal const int MaximumTextLength = 64 * 1024;
    internal const int MaximumLoadedModuleCount = 1_000_000;

    internal const string PlatformStatusFileName = "platform-status.json";
    internal const int PlatformStatusSchemaVersion = 1;
    internal const int MaximumGames = 4096;

    internal const string LibraryFileName = "library.json";
    internal const int LibrarySchemaVersion = 1;

    internal const int MaximumSnapshotBytes = 8 * 1024 * 1024;
    private const int MaximumJsonDepth = 16;
    private const int SettingsSchemaVersion = 1;

    private static readonly JsonSerializerOptions CommandSurfaceJson = CreateCommandSurfaceJsonOptions();
    private static readonly JsonSerializerOptions PlatformStatusJson = CreatePlatformStatusJsonOptions();

    private readonly string _catalogRoot;
    private readonly string _readModelsRoot;

    internal StaticReadModelStore(string catalogRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(catalogRoot);
        _catalogRoot = Path.GetFullPath(catalogRoot);
        _readModelsRoot = Path.Combine(_catalogRoot, "v1", "read-models");
    }

    internal static StaticReadModelStore ForPaths(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new StaticReadModelStore(Path.Combine(paths.Data, "catalog"));
    }

    internal static StaticReadModelStore ForBundle(string releaseRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(releaseRoot);
        return new StaticReadModelStore(Path.Combine(releaseRoot, "catalog"));
    }

    internal static string ScopeFor(ProductPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return ReadModelCompatibilityRules.ScopeFor(paths.ProfileRoot, paths.PortableRoot);
    }

    internal string CatalogRoot => _catalogRoot;
    internal string Root => _readModelsRoot;
    internal bool HasCatalogState =>
        Directory.Exists(_catalogRoot) || File.Exists(Path.Combine(_catalogRoot, "v1", "current.json"));

    internal string SnapshotPath(string fileName) => Path.Combine(_readModelsRoot, fileName);
    internal string CommandSurfacePath => SnapshotPath(CommandSurfaceFileName);
    internal string PlatformStatusPath => SnapshotPath(PlatformStatusFileName);

    // ---- Command surface snapshot ---------------------------------------------------------

    internal bool TryReadCommandSurface(
        ReadModelCompatibility expected,
        out CommandSurfaceSnapshot? snapshot,
        out string? error) =>
        TryReadCommandSurface(expected, out snapshot, out error, out _);

    internal bool TryReadCommandSurface(
        ReadModelCompatibility expected,
        out CommandSurfaceSnapshot? snapshot,
        out string? error,
        out SnapshotReadStatus status)
    {
        snapshot = null;
        error = null;
        status = SnapshotReadStatus.Missing;
        if (!File.Exists(CommandSurfacePath))
        {
            error = "No command surface snapshot has been published.";
            return false;
        }

        status = SnapshotReadStatus.Corrupt;
        try
        {
            var bytes = RegularFile.ReadAllBytes(CommandSurfacePath, MaximumSnapshotBytes);
            CommandSurfaceSnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<CommandSurfaceSnapshot>(bytes, CommandSurfaceJson);
            }
            catch (JsonException exception)
            {
                error = $"Command surface snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Command surface snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Command surface snapshot is empty.";
                return false;
            }
            // A readable document written by another build/schema is incompatible, not corrupt: the
            // active composition rebuilds and republishes it instead of rendering minimal help.
            if (parsed.SchemaVersion != CommandSurfaceSchemaVersion)
            {
                status = SnapshotReadStatus.Incompatible;
                error = $"Command surface snapshot schema {parsed.SchemaVersion} is unsupported.";
                return false;
            }
            if (!ValidateCommandSurface(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            status = SnapshotReadStatus.Incompatible;
            if (!ReadModelCompatibilityRules.ValidateCompatibility(
                    parsed.Scope,
                    parsed.ValidationContext,
                    expected,
                    out var compatibilityError))
            {
                error = compatibilityError;
                return false;
            }
            status = SnapshotReadStatus.Loaded;
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Command surface snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    internal void WriteCommandSurface(CommandSurfaceSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!ValidateCommandSurface(snapshot, out var validationError))
            throw new ArgumentException(validationError, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, CommandSurfaceJson);
        WriteBounded(CommandSurfacePath, bytes);
    }

    internal static bool ValidateCommandSurface(CommandSurfaceSnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != CommandSurfaceSchemaVersion)
        {
            error = $"Command surface snapshot schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (!IsBoundedText(snapshot.Origin, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no valid origin.";
            return false;
        }
        if (!IsBoundedText(snapshot.Scope, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no valid scope.";
            return false;
        }
        if (!IsBoundedText(snapshot.Generation, MaximumShortStringLength)
            || !ModuleCatalogStore.IsSafeGeneration(snapshot.Generation))
        {
            error = "Command surface snapshot has no valid catalog generation.";
            return false;
        }
        if (snapshot.ObservedAt == default)
        {
            error = "Command surface snapshot has no observation time.";
            return false;
        }
        if (snapshot.ValidationContext is not { } validation
            || !IsBoundedText(validation.ProductVersion, MaximumShortStringLength)
            || !IsBoundedText(validation.ModuleContractVersion, MaximumShortStringLength))
        {
            error = "Command surface snapshot has no validation context.";
            return false;
        }
        if (!IsBoundedText(validation.CatalogGeneration, MaximumShortStringLength)
            || !string.Equals(
                snapshot.Generation,
                validation.CatalogGeneration,
                StringComparison.Ordinal))
        {
            error = "Command surface snapshot generation does not match its validation context.";
            return false;
        }
        if (!IsOptionalBoundedText(validation.TrustMode, MaximumShortStringLength)
            || !IsOptionalBoundedText(validation.CatalogRevision, MaximumShortStringLength))
        {
            error = "Command surface snapshot validation context is too large.";
            return false;
        }
        if (snapshot.Roots is not { } roots
            || roots.LoadedModuleCount < 0
            || roots.LoadedModuleCount > MaximumLoadedModuleCount)
        {
            error = "Command surface snapshot roots metadata is missing or invalid.";
            return false;
        }
        if (roots.GameCommandRoots is null || roots.GameCommandRoots.Count > MaximumGameRoots)
        {
            error = "Command surface snapshot game roots list is missing or too large.";
            return false;
        }
        var seenRoots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.GameCommandRoots)
        {
            if (!IsBoundedText(root, MaximumShortStringLength)
                || root.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            {
                error = "Command surface snapshot contains an invalid game root.";
                return false;
            }
            if (!seenRoots.Add(root))
            {
                error = $"Command surface snapshot contains duplicate game root '{root}'.";
                return false;
            }
        }
        if (roots.DynamicCommandRoots is null
            || roots.DynamicCommandRoots.Count > MaximumGameRoots)
        {
            error = "Command surface snapshot dynamic roots list is missing or too large.";
            return false;
        }
        var seenDynamicRoots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var root in roots.DynamicCommandRoots)
        {
            if (!IsBoundedText(root, MaximumShortStringLength)
                || root.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            {
                error = "Command surface snapshot contains an invalid dynamic command root.";
                return false;
            }
            if (!seenDynamicRoots.Add(root))
            {
                error = $"Command surface snapshot contains duplicate dynamic command root '{root}'.";
                return false;
            }
        }
        if (snapshot.Groups is null || snapshot.Groups.Count > MaximumGroups)
        {
            error = "Command surface snapshot group list is missing or too large.";
            return false;
        }
        foreach (var group in snapshot.Groups)
        {
            if (group is null
                || !IsBoundedText(group.Name, MaximumShortStringLength)
                || group.Name.Any(ch => char.IsControl(ch) || char.IsWhiteSpace(ch)))
            {
                error = "Command surface snapshot contains an invalid group name.";
                return false;
            }
            if (group.Summary is null || group.Summary.Length > MaximumTextLength)
            {
                error = $"Command surface snapshot group '{group.Name}' has an invalid summary.";
                return false;
            }
        }
        if (snapshot.Commands is null || snapshot.Commands.Count > MaximumCommands)
        {
            error = "Command surface snapshot command list is missing or too large.";
            return false;
        }
        var seenRoutes = new HashSet<Respect.CommandLine.CommandId>();
        foreach (var command in snapshot.Commands)
        {
            if (command is null || !IsBoundedText(command.SourceId, MaximumShortStringLength))
            {
                error = "Command surface snapshot contains a command without a valid source id.";
                return false;
            }
            if (command.Declaration is null)
            {
                error = "Command surface snapshot contains a command without a declaration.";
                return false;
            }
            if (!TryValidateDeclaration(command.Declaration, out var route, out var declarationError))
            {
                error = $"Command surface snapshot command is invalid: {declarationError}";
                return false;
            }
            if (!seenRoutes.Add(route.Id))
            {
                error = $"Command surface snapshot has duplicate command route '{route.Id.Value}'.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    internal static TimeSpan CommandSurfaceAge(CommandSurfaceSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var age = now.ToUniversalTime() - snapshot.ObservedAt.ToUniversalTime();
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    // ---- Platform status snapshot ---------------------------------------------------------

    internal bool TryReadPlatformStatus(
        ReadModelCompatibility expected,
        out PlatformStatusSnapshot? snapshot,
        out string? error)
    {
        snapshot = null;
        error = null;
        if (!File.Exists(PlatformStatusPath))
        {
            error = "No status snapshot has been published.";
            return false;
        }

        try
        {
            var bytes = RegularFile.ReadAllBytes(PlatformStatusPath, MaximumSnapshotBytes);
            PlatformStatusSnapshot? parsed;
            try
            {
                parsed = JsonSerializer.Deserialize<PlatformStatusSnapshot>(bytes, PlatformStatusJson);
            }
            catch (JsonException exception)
            {
                error = $"Status snapshot is corrupt: {exception.Message}";
                return false;
            }
            catch (NotSupportedException exception)
            {
                error = $"Status snapshot is not supported: {exception.Message}";
                return false;
            }

            if (parsed is null)
            {
                error = "Status snapshot is empty.";
                return false;
            }
            if (!ValidatePlatformStatus(parsed, out var validationError))
            {
                error = validationError;
                return false;
            }
            if (!ReadModelCompatibilityRules.ValidateCompatibility(
                    parsed.Scope,
                    parsed.ValidationContext,
                    expected,
                    out var compatibilityError))
            {
                error = compatibilityError;
                return false;
            }
            snapshot = parsed;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = $"Status snapshot could not be read: {exception.Message}";
            return false;
        }
    }

    internal void WritePlatformStatus(PlatformStatusSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!ValidatePlatformStatus(snapshot, out var validationError))
            throw new ArgumentException(validationError, nameof(snapshot));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(snapshot, PlatformStatusJson);
        WriteBounded(PlatformStatusPath, bytes);
    }

    internal static bool ValidatePlatformStatus(PlatformStatusSnapshot snapshot, out string error)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.SchemaVersion != PlatformStatusSchemaVersion)
        {
            error = $"Status snapshot schema {snapshot.SchemaVersion} is unsupported.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Origin))
        {
            error = "Status snapshot has no origin.";
            return false;
        }
        if (string.IsNullOrWhiteSpace(snapshot.Scope))
        {
            error = "Status snapshot has no scope.";
            return false;
        }
        if (snapshot.ObservedAt == default || snapshot.ExpiresAt == default)
        {
            error = "Status snapshot has no observation or expiry time.";
            return false;
        }
        if (snapshot.ExpiresAt <= snapshot.ObservedAt)
        {
            error = "Status snapshot expiry must be after its observation time.";
            return false;
        }
        if (snapshot.ValidationContext is null
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ProductVersion)
            || string.IsNullOrWhiteSpace(snapshot.ValidationContext.ModuleContractVersion))
        {
            error = "Status snapshot has no validation context.";
            return false;
        }
        if (snapshot.Games is null || snapshot.Games.Count > MaximumGames)
        {
            error = "Status snapshot game list is missing or too large.";
            return false;
        }
        foreach (var game in snapshot.Games)
        {
            if (game is null)
            {
                error = "Status snapshot contains a null game record.";
                return false;
            }
            if (string.IsNullOrWhiteSpace(game.Id) || string.IsNullOrWhiteSpace(game.DisplayName))
            {
                error = "Status snapshot game record has no id or display name.";
                return false;
            }
            if (game.Status is null && string.IsNullOrWhiteSpace(game.Error))
            {
                error = $"Status snapshot game '{game.Id}' has neither a status nor an error.";
                return false;
            }
            if (game.Status is not null && game.Error is not null)
            {
                error = $"Status snapshot game '{game.Id}' has both a status and an error.";
                return false;
            }
            if (game.Status is not null
                && (string.IsNullOrWhiteSpace(game.Status.Id)
                    || string.IsNullOrWhiteSpace(game.Status.DisplayName)))
            {
                error = $"Status snapshot game '{game.Id}' has an invalid status record.";
                return false;
            }
        }
        if (snapshot.Stats is null || snapshot.Stats.Count > MaximumGames)
        {
            error = "Status snapshot stats list is missing or too large.";
            return false;
        }
        foreach (var stats in snapshot.Stats)
        {
            if (stats is null)
            {
                error = "Status snapshot contains a null stats record.";
                return false;
            }
        }
        error = string.Empty;
        return true;
    }

    internal static TimeSpan PlatformStatusAge(PlatformStatusSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var age = now.ToUniversalTime() - snapshot.ObservedAt.ToUniversalTime();
        return age < TimeSpan.Zero ? TimeSpan.Zero : age;
    }

    internal static bool IsPlatformStatusStale(PlatformStatusSnapshot snapshot, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        return now.ToUniversalTime() >= snapshot.ExpiresAt.ToUniversalTime();
    }

    internal static string FormatAge(TimeSpan age)
    {
        if (age < TimeSpan.Zero)
            age = TimeSpan.Zero;
        if (age < TimeSpan.FromSeconds(1))
            return "just now";
        if (age < TimeSpan.FromMinutes(1))
            return $"{(int)age.TotalSeconds}s ago";
        if (age < TimeSpan.FromHours(1))
            return $"{(int)age.TotalMinutes}m ago";
        if (age < TimeSpan.FromDays(1))
        {
            var hours = (int)age.TotalHours;
            var minutes = age.Minutes;
            return minutes == 0 ? $"{hours}h ago" : $"{hours}h {minutes}m ago";
        }
        var days = (int)age.TotalDays;
        var remainingHours = age.Hours;
        return remainingHours == 0
            ? $"{days}d ago"
            : $"{days}d {remainingHours}h ago";
    }

    // ---- Settings read model (stored trust mode) ------------------------------------------

    internal static string SettingsPathFor(ProductPaths paths) =>
        Path.Combine(paths.Data, "catalog", "v1", "settings.json");

    internal static bool HasReadableSettingsModel(ProductPaths paths) =>
        TryReadTrustMode(paths, out _);

    internal static bool TryReadTrustMode(ProductPaths paths, out string? storedTrustMode)
    {
        storedTrustMode = null;
        var path = SettingsPathFor(paths);
        if (!File.Exists(path))
            return false;
        try
        {
            using var document = JsonDocument.Parse(RegularFile.ReadAllText(path));
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || !root.TryGetProperty("schemaVersion", out var schema)
                || schema.GetInt32() != SettingsSchemaVersion
                || !root.TryGetProperty("storedTrustMode", out var mode))
            {
                return false;
            }
            storedTrustMode = mode.ValueKind == JsonValueKind.String ? mode.GetString() : null;
            return true;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or InvalidOperationException)
        {
            return false;
        }
    }

    internal static void WriteTrustMode(ProductPaths paths, string? storedTrustMode)
    {
        try
        {
            var path = SettingsPathFor(paths);
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);
            var buffer = new ArrayBufferWriter<byte>();
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = false }))
            {
                writer.WriteStartObject();
                writer.WriteNumber("schemaVersion", SettingsSchemaVersion);
                if (storedTrustMode is null)
                    writer.WriteNull("storedTrustMode");
                else
                    writer.WriteString("storedTrustMode", storedTrustMode);
                writer.WriteEndObject();
            }
            AtomicFile.Write(path, buffer.WrittenSpan.ToArray());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or NotSupportedException)
        {
            // The read model is an optimization. A profile whose filesystem refuses it simply
            // keeps the active fallback until the next successful write.
        }
    }

    private void WriteBounded(string path, byte[] bytes)
    {
        if (bytes.Length > MaximumSnapshotBytes)
        {
            throw new InvalidOperationException(
                $"Read-model snapshot is {bytes.Length} bytes, above the {MaximumSnapshotBytes}-byte limit.");
        }
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        AtomicFile.Write(path, bytes);
    }

    private static bool TryValidateDeclaration(
        CommandDeclaration declaration,
        out RespectAdapter.CommandRoute route,
        out string? error)
    {
        route = default;
        if (declaration.Summary is { Length: > MaximumTextLength }
            || declaration.Description is { Length: > MaximumTextLength }
            || declaration.Preflight is { Length: > MaximumShortStringLength }
            || declaration.PayloadType is { Length: > MaximumShortStringLength })
        {
            error = "a text field exceeds the bound.";
            return false;
        }
        if (declaration.Examples is { } examples
            && (examples.Count > MaximumExamplesPerCommand
                || examples.Any(example =>
                    string.IsNullOrEmpty(example) || example.Length > MaximumTextLength)))
        {
            error = "the examples list is too large or contains an invalid entry.";
            return false;
        }
        if (declaration.Params is null || declaration.Params.Count > MaximumParamsPerCommand)
        {
            error = "the parameter list is missing or too large.";
            return false;
        }
        foreach (var param in declaration.Params)
        {
            if (param is null
                || !IsBoundedText(param.Name, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.LongName, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.ShortName, MaximumShortStringLength)
                || !IsOptionalBoundedText(param.Help, MaximumTextLength)
                || !IsOptionalBoundedText(param.CompleterTypeName, MaximumTextLength)
                || !IsOptionalBoundedText(param.IdTypeName, MaximumTextLength)
                || !IsBoundedList(param.EnumValues)
                || !IsBoundedList(param.Dependencies)
                || !IsBoundedList(param.Requires))
            {
                error = "a parameter has a missing or oversized field.";
                return false;
            }
        }

        if (!RespectAdapter.TryRoute(declaration.Id, out route, out var routeError))
        {
            error = routeError ?? "the command id cannot be routed.";
            return false;
        }
        try
        {
            var contribution = RespectAdapter.ToContribution(
                new PluginId("command-surface.snapshot"), declaration, route);
            if (!DescriptorValidator.Validate(contribution.Descriptor).IsValid)
            {
                error = "the descriptor failed surface validation.";
                return false;
            }
        }
        catch (Exception exception) when (exception is ArgumentException
            or InvalidOperationException
            or NotSupportedException)
        {
            error = exception.Message;
            return false;
        }
        error = null;
        return true;
    }

    private static bool IsBoundedText(string? value, int maximumLength) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= maximumLength;

    private static bool IsOptionalBoundedText(string? value, int maximumLength) =>
        value is null || value.Length <= maximumLength;

    private static bool IsBoundedList(string[]? values) =>
        values is null || (values.Length <= MaximumListItems
            && values.All(value =>
                !string.IsNullOrWhiteSpace(value) && value.Length <= MaximumShortStringLength));

    private static JsonSerializerOptions CreateCommandSurfaceJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            MaxDepth = MaximumJsonDepth,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            NumberHandling = JsonNumberHandling.Strict,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false));
        options.Converters.Add(new CommandIdJsonConverter());
        return options;
    }

    private static JsonSerializerOptions CreatePlatformStatusJsonOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private sealed class CommandIdJsonConverter : JsonConverter<Re.Abi.CommandId>
    {
        public override Re.Abi.CommandId Read(
            ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.String)
                throw new JsonException("A command id must be a string.");
            var value = reader.GetString();
            if (string.IsNullOrEmpty(value))
                throw new JsonException("A command id must not be empty.");
            return new Re.Abi.CommandId(value);
        }

        public override void Write(
            Utf8JsonWriter writer, Re.Abi.CommandId value, JsonSerializerOptions options) =>
            writer.WriteStringValue(value.Value);
    }
}
