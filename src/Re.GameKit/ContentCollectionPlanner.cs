using System.Text.Json;
using Re.Product;

namespace Re.GameKit;

/// <summary>Parses and validates one portable collection document. It is a pure plan: no provider
/// lookup, download or target write happens here.</summary>
public static class ContentCollectionPlanner
{
    private static readonly JsonSerializerOptions Json = AtomicFile.JsonOptions;

    /// <summary>Parses schema-3 JSON. A malformed or unsupported document is a typed refusal.</summary>
    public static ContentCollection Parse(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        ContentCollection? collection;
        try
        {
            collection = JsonSerializer.Deserialize<ContentCollection>(json, Json);
        }
        catch (JsonException exception)
        {
            throw new ContentCapabilityException(
                ContentCollectionErrorCodes.InvalidDocument,
                $"The collection is not valid JSON: {exception.Message}");
        }
        if (collection is null)
        {
            throw new ContentCapabilityException(
                ContentCollectionErrorCodes.InvalidDocument,
                "The collection document is empty.");
        }
        if (collection.SchemaVersion != ContentCollectionSchemas.Current)
        {
            throw new ContentCapabilityException(
                ContentCollectionErrorCodes.UnsupportedSchema,
                $"Collection schema {collection.SchemaVersion} is not supported; "
                + $"expected {ContentCollectionSchemas.Current}.");
        }
        return collection;
    }

    /// <summary>Reads and parses one collection file.</summary>
    public static async Task<ContentCollection> LoadAsync(
        string path,
        CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string text;
        try
        {
            text = await RegularFile.ReadAllTextAsync(path, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ContentCapabilityException(
                ContentCollectionErrorCodes.InvalidDocument,
                $"The collection '{path}' cannot be read: {exception.Message}");
        }
        return Parse(text);
    }

    /// <summary>Selects optional entries, checks phase/rules/patches and returns the ordered phases.
    /// A collection with no conflict still needs a game adapter before any target is written.</summary>
    public static ContentCollectionPlan Plan(
        ContentCollection collection,
        ContentCollectionChoices? choices = null)
    {
        ArgumentNullException.ThrowIfNull(collection);
        choices ??= new ContentCollectionChoices();
        var conflicts = new List<ContentFileConflict>();
        var warnings = new List<string>();
        var phases = new List<string>();
        foreach (var phase in collection.Phases ?? [])
        {
            if (string.IsNullOrWhiteSpace(phase) || phases.Contains(phase, StringComparer.Ordinal))
            {
                conflicts.Add(Conflict(
                    string.Empty,
                    ContentCollectionErrorCodes.InvalidPhase,
                    $"The phase '{phase}' is empty or declared twice."));
                continue;
            }
            phases.Add(phase);
        }
        if (phases.Count == 0)
        {
            conflicts.Add(Conflict(
                string.Empty,
                ContentCollectionErrorCodes.InvalidPhase,
                "The collection declares no phases."));
        }

        var selected = new List<ContentCollectionEntry>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in collection.Entries ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || !ids.Add(entry.Id))
            {
                conflicts.Add(Conflict(
                    entry.Id,
                    ContentCollectionErrorCodes.DuplicateEntry,
                    $"The entry id '{entry.Id}' is empty or duplicated."));
                continue;
            }
            if (!phases.Contains(entry.Phase, StringComparer.Ordinal))
            {
                conflicts.Add(Conflict(
                    entry.Id,
                    ContentCollectionErrorCodes.UnknownPhase,
                    $"The entry '{entry.Id}' names undeclared phase '{entry.Phase}'."));
                continue;
            }
            if (entry.Optional && !choices.Includes(entry.Id))
                continue;
            selected.Add(entry);
        }

        var selectedIds = selected.Select(entry => entry.Id)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var entry in selected)
        {
            foreach (var dependency in entry.DependsOn ?? [])
            {
                if (!selectedIds.Contains(dependency))
                {
                    conflicts.Add(Conflict(
                        entry.Id,
                        ContentCollectionErrorCodes.MissingDependency,
                        $"The entry '{entry.Id}' requires missing '{dependency}'."));
                }
            }
            foreach (var conflict in entry.ConflictsWith ?? [])
            {
                if (selectedIds.Contains(conflict)
                    && string.CompareOrdinal(entry.Id, conflict) < 0)
                {
                    conflicts.Add(Conflict(
                        entry.Id,
                        ContentCollectionErrorCodes.EntryConflict,
                        $"The entries '{entry.Id}' and '{conflict}' conflict."));
                }
            }
            var patchTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (var patch in entry.Patches ?? [])
            {
                if (!PathSafety.TryRelative(patch.Target, out var target))
                {
                    conflicts.Add(Conflict(
                        entry.Id,
                        ContentCollectionErrorCodes.PatchEscape,
                        $"The patch target '{patch.Target}' is not confined."));
                    continue;
                }
                var source = patch.Source;
                if (source is not null && !PathSafety.TryRelative(source, out _))
                {
                    conflicts.Add(Conflict(
                        entry.Id,
                        ContentCollectionErrorCodes.PatchEscape,
                        $"The patch source '{source}' is not confined."));
                    continue;
                }
                if (!patchTargets.Add(target))
                {
                    conflicts.Add(Conflict(
                        entry.Id,
                        ContentCollectionErrorCodes.DuplicatePatch,
                        $"The entry '{entry.Id}' patches '{target}' twice."));
                }
                if (patch.Remove && source is not null)
                {
                    warnings.Add(
                        $"The patch '{target}' names a source and Remove; the game decides which wins.");
                }
            }
        }

        var phasePlans = phases.Select(phase => new ContentCollectionPhasePlan(
                phase,
                selected.Where(entry => string.Equals(entry.Phase, phase, StringComparison.Ordinal))
                    .Select(entry => entry.Id)
                    .ToArray()))
            .ToArray();
        var choiceMap = new Dictionary<string, string>(StringComparer.Ordinal);
        if (choices.Values is not null)
        {
            foreach (var (key, value) in choices.Values)
                choiceMap[key] = value;
        }
        return new ContentCollectionPlan(
            collection.Id,
            collection.GameId,
            conflicts.Count == 0,
            phasePlans,
            conflicts,
            warnings,
            choiceMap);
    }

    private static ContentFileConflict Conflict(string entryId, string kind, string message) =>
        new(new ContentFileTarget("collection", entryId), [entryId], kind, message);
}
