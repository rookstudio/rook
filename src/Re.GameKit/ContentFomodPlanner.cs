using System.Xml.Linq;
using Re.Product;

namespace Re.GameKit;

/// <summary>Stable refusals for a headless FOMOD plan.</summary>
public static class ContentFomodErrorCodes
{
    /// <summary>The archive has no <c>fomod/ModuleConfig.xml</c>.</summary>
    public const string MissingConfig = "content.fomod.missing-config";

    /// <summary>A required group has no selected plugin, or the selection is unknown.</summary>
    public const string ChoiceRequired = "content.fomod.choice-required";

    /// <summary>A file source or destination is not a confined relative path.</summary>
    public const string PathEscape = "content.fomod.path-escape";

    /// <summary>Two selected plugins install the same destination.</summary>
    public const string DuplicateTarget = "content.fomod.duplicate-target";

    /// <summary>A dependency cannot be evaluated headlessly (for example a file dependency).</summary>
    public const string UnresolvedCondition = "content.fomod.unresolved-condition";

    /// <summary>The archive format is not supported.</summary>
    public const string UnsupportedFormat = "content.fomod.unsupported-format";

    /// <summary>The XML is malformed or uses a shape this reader does not understand.</summary>
    public const string InvalidConfig = "content.fomod.invalid-config";
}

/// <summary>One file a FOMOD plugin installs.</summary>
public sealed record ContentFomodFile(string Source, string Destination);

/// <summary>One selected or available plugin.</summary>
public sealed record ContentFomodPlugin(
    string Group,
    string Name,
    IReadOnlyList<ContentFomodFile> Files,
    IReadOnlyList<string> Flags);

/// <summary>One value a FOMOD group offers.</summary>
public sealed record ContentFomodChoiceOption(string Id, string Label);

/// <summary>A FOMOD group a caller can answer by id. <see cref="Multiple"/> follows the FOMOD
/// SelectAny type (a comma-separated answer); SelectAll expands automatically, so it is listed for
/// display but needs no answer. The group is listed even when a required answer is missing, so a
/// surface can show every available option without a second parse.</summary>
public sealed record ContentFomodChoiceGroup(
    string Id,
    string Label,
    bool Multiple,
    IReadOnlyList<ContentFomodChoiceOption> Options);

/// <summary>A read-only FOMOD selection. It names exact files and never applies them; a caller
/// hands the selected sources to <see cref="ContentArchiveInstaller"/>.</summary>
public sealed record ContentFomodPlan(
    string ModuleName,
    string ArchivePath,
    string ArchiveSha256,
    string PlanHash,
    bool CanApply,
    IReadOnlyList<ContentFomodFile> Files,
    IReadOnlyList<ContentFomodPlugin> SelectedPlugins,
    IReadOnlyList<string> Flags,
    IReadOnlyList<ContentFileConflict> Conflicts,
    IReadOnlyList<string> Warnings,
    IReadOnlyDictionary<string, string> Choices)
{
    /// <summary>Every group this archive offers, with all of its options. Empty for a plan built
    /// positionally by older callers.</summary>
    public IReadOnlyList<ContentFomodChoiceGroup> ChoiceGroups { get; init; } = [];
}

/// <summary>Reads a FOMOD <c>ModuleConfig.xml</c> with explicit headless choices. It supports
/// SelectAll, SelectExactlyOne and SelectAny groups; flag and game-version dependencies; and
/// conditional file installs. A file dependency is resolved through an optional installed-file
/// inventory; when no inventory is supplied it is reported as unresolved rather than guessed. The
/// parser never writes a game target.</summary>
public static class ContentFomodPlanner
{
    private static readonly string[] Ops = ["And", "Or"];

    /// <summary>Reads the archive's FOMOD config without an installed-file inventory.</summary>
    public static Task<ContentFomodPlan> PlanAsync(
        string archivePath,
        string? gameVersion,
        ContentInstallChoices choices,
        CancellationToken ct = default) =>
        PlanAsync(archivePath, gameVersion, choices, inventory: null, ct);

    /// <summary>Reads the archive's FOMOD config and returns the selected files. An optional
    /// read-only installed-file inventory resolves file dependencies; null keeps them explicitly
    /// unresolved.</summary>
    public static async Task<ContentFomodPlan> PlanAsync(
        string archivePath,
        string? gameVersion,
        ContentInstallChoices choices,
        IInstalledFileInventory? inventory,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(archivePath);
        ArgumentNullException.ThrowIfNull(choices);
        var archive = Path.GetFullPath(archivePath);
        if (!File.Exists(archive))
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.MissingConfig,
                $"The archive '{archive}' does not exist.");
        }

        string archiveSha;
        try
        {
            archiveSha = await AtomicFile.Sha256Async(archive, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.MissingConfig,
                $"The archive '{archive}' cannot be read: {exception.Message}");
        }

        var staging = Path.Combine(
            Path.GetTempPath(), "rook-fomod-" + Guid.NewGuid().ToString("n"));
        try
        {
            Directory.CreateDirectory(staging);
            try
            {
                await Archives.ExtractAsync(archive, staging, ct: ct).ConfigureAwait(false);
            }
            catch (ArchiveUnsupportedException exception)
            {
                throw new ContentCapabilityException(
                    ContentFomodErrorCodes.UnsupportedFormat, exception.Message);
            }
            catch (Exception exception) when (exception is InvalidDataException
                or IOException or UnauthorizedAccessException or ArchiveLimitException)
            {
                throw new ContentCapabilityException(
                    ContentFomodErrorCodes.InvalidConfig,
                    $"The archive '{archive}' cannot be read: {exception.Message}");
            }

            var config = Directory.EnumerateFiles(staging, "ModuleConfig.xml", SearchOption.AllDirectories)
                .FirstOrDefault(path => path.Replace('\\', '/').EndsWith(
                    "/fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase));
            if (config is null)
            {
                throw new ContentCapabilityException(
                    ContentFomodErrorCodes.MissingConfig,
                    "The archive has no fomod/ModuleConfig.xml.");
            }

            XDocument document;
            try
            {
                document = XDocument.Load(config, LoadOptions.None);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
                or System.Xml.XmlException)
            {
                throw new ContentCapabilityException(
                    ContentFomodErrorCodes.InvalidConfig,
                    $"The FOMOD configuration is not valid XML: {exception.Message}");
            }

            return Parse(document, archive, archiveSha, gameVersion, choices, inventory);
        }
        finally
        {
            try
            {
                if (Directory.Exists(staging))
                    Directory.Delete(staging, recursive: true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // A temporary extraction is rebuildable; a cleanup failure must not hide a plan.
            }
        }
    }

    /// <summary>Reads a FOMOD config already in memory. The archive is never extracted; the
    /// config entry is parsed from its bytes and every group is reported through
    /// <see cref="ContentFomodPlan.ChoiceGroups"/>, including groups whose required answer is
    /// missing. A missing config and an unreadable archive raise the same stable refusals as
    /// <c>PlanAsync</c>.</summary>
    public static ContentFomodPlan Plan(
        byte[] archive,
        string? gameVersion,
        ContentInstallChoices choices,
        IInstalledFileInventory? inventory = null)
    {
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(choices);
        IReadOnlyList<ArchiveEntryData> entries;
        try
        {
            entries = Archives.ReadAll(archive);
        }
        catch (ArchiveUnsupportedException exception)
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.UnsupportedFormat, exception.Message);
        }
        catch (Exception exception) when (exception is InvalidDataException
            or IOException or UnauthorizedAccessException or ArchiveLimitException
            or PathSafetyException)
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.InvalidConfig,
                $"The archive cannot be read: {exception.Message}");
        }

        var config = entries
            .Where(entry => !entry.IsDirectory && IsConfigPath(entry.Path))
            .OrderBy(entry => entry.Path.Replace('\\', '/').Count(character => character == '/'))
            .ThenBy(
                entry => entry.Path.Replace('\\', '/'),
                StringComparer.Ordinal)
            .FirstOrDefault();
        if (config is null)
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.MissingConfig,
                "The archive has no fomod/ModuleConfig.xml.");
        }

        XDocument document;
        try
        {
            using var stream = new MemoryStream(config.Content, writable: false);
            document = XDocument.Load(stream, LoadOptions.None);
        }
        catch (System.Xml.XmlException exception)
        {
            throw new ContentCapabilityException(
                ContentFomodErrorCodes.InvalidConfig,
                $"The FOMOD configuration is not valid XML: {exception.Message}");
        }

        return Parse(
            document,
            string.Empty,
            Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(archive)),
            gameVersion,
            choices,
            inventory);
    }

    private static bool IsConfigPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        return normalized.Equals("fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith(
                "/fomod/ModuleConfig.xml", StringComparison.OrdinalIgnoreCase);
    }

    private static ContentFomodPlan Parse(
        XDocument document,
        string archive,
        string archiveSha,
        string? gameVersion,
        ContentInstallChoices choices,
        IInstalledFileInventory? inventory)
    {
        var root = document.Root
            ?? throw Invalid("The FOMOD configuration has no root element.");
        var moduleName = Child(root, "moduleName")?.Value.Trim() ?? "FOMOD";
        var conflicts = new List<ContentFileConflict>();
        var warnings = new List<string>();
        var selected = new List<ContentFomodPlugin>();
        var flags = new HashSet<string>(StringComparer.Ordinal);
        var files = new List<ContentFomodFile>();
        var choiceMap = new Dictionary<string, string>(StringComparer.Ordinal);
        var choiceGroups = new List<ContentFomodChoiceGroup>();

        foreach (var step in Children(root, "installSteps").SelectMany(step =>
                     Children(step, "installStep")))
        {
            foreach (var group in Children(step, "optionalFileGroups").SelectMany(group =>
                         Children(group, "group")))
            {
                ParseGroup(
                    group,
                    choices,
                    selected,
                    choiceGroups,
                    flags,
                    gameVersion,
                    inventory,
                    conflicts,
                    warnings);
            }
        }

        foreach (var plugin in selected)
        {
            foreach (var file in plugin.Files)
                AddFile(file.Source, file.Destination, files, conflicts);
        }

        foreach (var patterns in Children(root, "conditionalFileInstalls"))
        {
            foreach (var pattern in Children(patterns, "patterns").SelectMany(pattern =>
                         Children(pattern, "pattern")))
            {
                var dependency = Child(pattern, "dependencies");
                if (dependency is null
                    || !Evaluate(dependency, flags, gameVersion, inventory, warnings))
                {
                    continue;
                }
                foreach (var file in Children(pattern, "files").SelectMany(file =>
                             Children(file, "file")))
                {
                    var source = Attribute(file, "source");
                    var destination = Attribute(file, "destination");
                    if (source is null || destination is null)
                        continue;
                    AddFile(source, destination, files, conflicts);
                }
            }
        }

        if (choices.Values is not null)
        {
            foreach (var (key, value) in choices.Values)
                choiceMap[key] = value;
        }

        return new ContentFomodPlan(
            moduleName,
            archive,
            archiveSha,
            Hash(moduleName, archiveSha, files, selected, flags, choiceMap),
            conflicts.Count == 0,
            files,
            selected,
            flags.Order(StringComparer.Ordinal).ToArray(),
            conflicts,
            warnings,
            choiceMap)
        {
            ChoiceGroups = choiceGroups,
        };
    }

    private static void ParseGroup(
        XElement group,
        ContentInstallChoices choices,
        List<ContentFomodPlugin> selected,
        List<ContentFomodChoiceGroup> choiceGroups,
        HashSet<string> flags,
        string? gameVersion,
        IInstalledFileInventory? inventory,
        List<ContentFileConflict> conflicts,
        List<string> warnings)
    {
        var groupName = Attribute(group, "name") ?? "group";
        var type = Attribute(group, "type") ?? "SelectExactlyOne";
        var plugins = Children(group, "plugins")
            .SelectMany(item => Children(item, "plugin"))
            .ToArray();
        if (plugins.Length == 0)
            return;
        if (!Evaluate(Child(group, "dependencies"), flags, gameVersion, inventory, warnings))
            return;

        var options = plugins
            .Select(plugin => Attribute(plugin, "name"))
            .Where(name => !string.IsNullOrEmpty(name))
            .Select(name => new ContentFomodChoiceOption(name!, name!))
            .ToArray();
        choiceGroups.Add(new ContentFomodChoiceGroup(
            groupName,
            groupName,
            type.Equals("SelectAny", StringComparison.OrdinalIgnoreCase),
            options));

        string[] chosen;
        var raw = choices.Get(groupName);
        if (type.Equals("SelectAll", StringComparison.OrdinalIgnoreCase))
        {
            chosen = plugins.Select(plugin => Attribute(plugin, "name") ?? string.Empty)
                .Where(name => name.Length > 0).ToArray();
        }
        else if (type.Equals("SelectAny", StringComparison.OrdinalIgnoreCase))
        {
            chosen = string.IsNullOrWhiteSpace(raw)
                ? []
                : raw.Split(',', StringSplitOptions.RemoveEmptyEntries
                    | StringSplitOptions.TrimEntries);
        }
        else if (type.Equals("SelectExactlyOne", StringComparison.OrdinalIgnoreCase)
            || type.Equals("SelectAtMostOne", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget("fomod", groupName),
                    [],
                    ContentFomodErrorCodes.ChoiceRequired,
                    $"The FOMOD group '{groupName}' needs an explicit selection."));
                return;
            }
            chosen = [raw.Trim()];
        }
        else
        {
            warnings.Add($"The FOMOD group '{groupName}' uses the unknown type '{type}'.");
            return;
        }

        foreach (var name in chosen)
        {
            var plugin = plugins.FirstOrDefault(item => string.Equals(
                Attribute(item, "name"), name, StringComparison.Ordinal));
            if (plugin is null)
            {
                conflicts.Add(new ContentFileConflict(
                    new ContentFileTarget("fomod", groupName),
                    [],
                    ContentFomodErrorCodes.ChoiceRequired,
                    $"The FOMOD group '{groupName}' has no plugin '{name}'."));
                continue;
            }
            if (plugin.Elements().Any(element => element.Name.LocalName == "dependencies")
                && !Evaluate(
                    Child(plugin, "dependencies"), flags, gameVersion, inventory, warnings))
            {
                continue;
            }

            var pluginFiles = Children(plugin, "files")
                .SelectMany(file => Children(file, "file"))
                .Select(file => new ContentFomodFile(
                    Attribute(file, "source") ?? string.Empty,
                    Attribute(file, "destination") ?? string.Empty))
                .Where(file => file.Source.Length > 0 && file.Destination.Length > 0)
                .ToArray();
            var pluginFlags = Children(plugin, "conditionFlags")
                .SelectMany(flag => Children(flag, "flag"))
                .Select(flag => flag.Value.Trim())
                .Where(flag => flag.Length > 0)
                .ToArray();
            foreach (var flag in pluginFlags)
                flags.Add(flag);
            var model = new ContentFomodPlugin(groupName, name, pluginFiles, pluginFlags);
            selected.Add(model);
        }
    }

    private static void AddFile(
        string source,
        string destination,
        List<ContentFomodFile> files,
        List<ContentFileConflict> conflicts)
    {
        if (!PathSafety.TryRelative(source, out var safeSource)
            || !PathSafety.TryRelative(destination, out var safeDestination))
        {
            conflicts.Add(new ContentFileConflict(
                new ContentFileTarget("fomod", destination),
                [],
                ContentFomodErrorCodes.PathEscape,
                $"The FOMOD file '{source}' -> '{destination}' is not confined."));
            return;
        }
        if (files.Any(file => string.Equals(
                file.Destination, safeDestination, StringComparison.Ordinal)))
        {
            conflicts.Add(new ContentFileConflict(
                new ContentFileTarget("fomod", safeDestination),
                [],
                ContentFomodErrorCodes.DuplicateTarget,
                $"Two selected FOMOD plugins install '{safeDestination}'."));
            return;
        }
        files.Add(new ContentFomodFile(safeSource, safeDestination));
    }

    private static bool Evaluate(
        XElement? dependency,
        IReadOnlySet<string> flags,
        string? gameVersion,
        IInstalledFileInventory? inventory,
        List<string> warnings)
    {
        if (dependency is null)
            return true;
        var kind = dependency.Name.LocalName;
        if (kind == "dependencies")
        {
            var children = dependency.Elements().ToArray();
            if (children.Length == 0)
                return true;
            var op = Attribute(dependency, "operator") ?? "And";
            if (!Ops.Contains(op, StringComparer.OrdinalIgnoreCase))
            {
                warnings.Add($"The FOMOD dependency operator '{op}' is not supported.");
                return false;
            }
            return op.Equals("Or", StringComparison.OrdinalIgnoreCase)
                ? children.Any(child =>
                    Evaluate(child, flags, gameVersion, inventory, warnings))
                : children.All(child =>
                    Evaluate(child, flags, gameVersion, inventory, warnings));
        }

        if (kind == "flagDependency")
        {
            var flag = Attribute(dependency, "flag");
            if (flag is null)
                return false;
            var value = Attribute(dependency, "value");
            return flags.Contains(flag)
                && (value is null || !value.Equals("false", StringComparison.OrdinalIgnoreCase));
        }

        if (kind == "gameDependency")
        {
            var condition = Attribute(dependency, "version");
            if (condition is null || gameVersion is null)
                return false;
            if (!Version.TryParse(condition, out var minimum)
                || !Version.TryParse(gameVersion, out var current))
            {
                warnings.Add(
                    $"The FOMOD game dependency '{condition}' cannot be compared with "
                    + $"'{gameVersion}'.");
                return false;
            }
            return current >= minimum;
        }

        if (kind == "fomodDependency")
            return true;

        if (kind == "fileDependency")
        {
            if (inventory is null)
            {
                warnings.Add(
                    "A FOMOD file dependency needs an installed-file inventory and is not "
                    + "evaluated headlessly.");
                return false;
            }
            var file = Attribute(dependency, "file");
            if (string.IsNullOrWhiteSpace(file)
                || !PathSafety.TryRelative(file, out var normalized))
            {
                warnings.Add(
                    $"The FOMOD file dependency '{file}' is not a confined relative path.");
                return false;
            }
            var state = Attribute(dependency, "state") ?? "Active";
            var observed = inventory.State(normalized);
            if (observed == InstalledFileState.Unknown)
            {
                warnings.Add(
                    $"A FOMOD file dependency on '{normalized}' cannot be resolved from the "
                    + "available installed-file inventory.");
                return false;
            }
            if (state.Equals("Active", StringComparison.OrdinalIgnoreCase))
                return observed == InstalledFileState.Active;
            if (state.Equals("Inactive", StringComparison.OrdinalIgnoreCase))
                return observed == InstalledFileState.Inactive;
            if (state.Equals("Missing", StringComparison.OrdinalIgnoreCase))
                return observed == InstalledFileState.Missing;
            warnings.Add($"The FOMOD file dependency state '{state}' is not supported.");
            return false;
        }

        warnings.Add($"The FOMOD dependency '{kind}' is not supported.");
        return false;
    }

    internal static string RecomputePlanHash(ContentFomodPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var flags = new HashSet<string>(
            plan.Flags ?? [],
            StringComparer.Ordinal);
        var choices = plan.Choices
            ?? new Dictionary<string, string>(StringComparer.Ordinal);
        return Hash(
            plan.ModuleName,
            plan.ArchiveSha256,
            plan.Files ?? [],
            plan.SelectedPlugins ?? [],
            flags,
            choices);
    }

    private static string Hash(
        string moduleName,
        string archiveSha,
        IReadOnlyList<ContentFomodFile> files,
        IReadOnlyList<ContentFomodPlugin> selected,
        IReadOnlySet<string> flags,
        IReadOnlyDictionary<string, string> choices)
    {
        var document = new
        {
            moduleName,
            archiveSha,
            files = files.Select(file => new { file.Source, file.Destination }),
            plugins = selected.Select(plugin => new
            {
                plugin.Group,
                plugin.Name,
                flags = plugin.Flags.Order(StringComparer.Ordinal),
            }),
            flags = flags.Order(StringComparer.Ordinal),
            choices = choices.OrderBy(pair => pair.Key, StringComparer.Ordinal),
        };
        return Convert.ToHexStringLower(
            System.Security.Cryptography.SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(
                    System.Text.Json.JsonSerializer.Serialize(document))));
    }

    private static XElement? Child(XElement parent, string name) =>
        parent.Elements().FirstOrDefault(element => element.Name.LocalName == name);

    private static IEnumerable<XElement> Children(XElement? parent, string name) =>
        parent is null
            ? []
            : parent.Elements().Where(element => element.Name.LocalName == name);

    private static string? Attribute(XElement element, string name) =>
        element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName == name)?.Value;

    private static ContentCapabilityException Invalid(string message) =>
        new(ContentFomodErrorCodes.InvalidConfig, message);
}
