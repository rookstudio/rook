using System.Globalization;
using Re.GameKit;

namespace Re.Steam;

/// <summary>One Workshop item Steam recorded for an app in <c>appworkshop_&lt;app&gt;.acf</c>.
/// <see cref="TimeUpdated"/> is Steam's own publication stamp for the copy on disk, so comparing
/// it with a recorded value tells an unchanged item from a republished one without downloading
/// anything.</summary>
public sealed record SteamWorkshopItem(
    ulong ItemId,
    long ManifestId,
    long TimeUpdated,
    long Size);

/// <summary>The Workshop state Steam keeps for one app. Rook only reads it: the Steam client owns
/// every write, and a missing file is an empty state rather than an error.</summary>
public sealed record SteamWorkshopState(uint AppId, IReadOnlyList<SteamWorkshopItem> Items)
{
    /// <summary>No recorded items for the app.</summary>
    public static SteamWorkshopState Empty(uint appId) => new(appId, []);

    /// <summary>One item's record, or null when Steam has not recorded it.</summary>
    public SteamWorkshopItem? Find(ulong itemId) =>
        Items.FirstOrDefault(item => item.ItemId == itemId);
}

/// <summary>Reads the per-app Workshop manifest Steam writes beside its app manifests. The
/// document is <c>WorkshopItemsInstalled { &lt;id&gt; { size manifest timeupdated } }</c>, with
/// <c>WorkshopItemDetails</c> carrying the same items when the client also tracks them as
/// subscribed. A malformed or unreadable file is reported as a manifest issue, never thrown.</summary>
internal static class SteamWorkshopManifest
{
    /// <summary>Reads one library's workshop manifest. Returns null when the file is absent.</summary>
    internal static (SteamWorkshopState? State, string? Issue) Read(
        SteamLibrary library,
        uint appId)
    {
        var path = Path.Combine(
            library.SteamApps,
            "workshop",
            $"appworkshop_{appId.ToString(CultureInfo.InvariantCulture)}.acf");
        if (!File.Exists(path))
            return (null, null);

        System.Collections.Generic.IReadOnlyDictionary<string, object> document;
        try
        {
            document = ValveKeyValues.Parse(RegularFile.ReadAllText(path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or FormatException)
        {
            return (null, $"workshop manifest is unreadable: {exception.Message}");
        }

        var root = ValveKeyValues.Object(document, "AppWorkshop") ?? document;
        var items = new Dictionary<ulong, SteamWorkshopItem>();
        Collect(items, ValveKeyValues.Object(root, "WorkshopItemsInstalled"));
        Collect(items, ValveKeyValues.Object(root, "WorkshopItemDetails"));
        return (new SteamWorkshopState(appId, [.. items.Values.OrderBy(item => item.ItemId)]), null);
    }

    private static void Collect(
        Dictionary<ulong, SteamWorkshopItem> items,
        System.Collections.Generic.IReadOnlyDictionary<string, object>? block)
    {
        if (block is null)
            return;
        foreach (var (key, value) in block)
        {
            if (!ulong.TryParse(key, NumberStyles.None, CultureInfo.InvariantCulture, out var itemId))
                continue;
            if (value is not System.Collections.Generic.IReadOnlyDictionary<string, object> entry)
                continue;
            var timeUpdated = Number(entry, "timeupdated");
            var manifest = Number(entry, "manifest") ?? Number(entry, "gtimeupdated") ?? 0;
            var size = Number(entry, "size") ?? 0;
            // WorkshopItemDetails is written after WorkshopItemsInstalled, so a later record wins.
            items[itemId] = new SteamWorkshopItem(itemId, manifest, timeUpdated ?? 0, size);
        }
    }

    private static long? Number(
        System.Collections.Generic.IReadOnlyDictionary<string, object> entry,
        string key) =>
        long.TryParse(
            ValveKeyValues.String(entry, key),
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var value)
            ? value
            : null;
}
