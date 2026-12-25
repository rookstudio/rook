using System.Text.Json;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.App.Headless.Tests.Support;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.Preferences;

namespace Rook.Desktop.Gallery;

/// <summary>Reads the concept's literal data arrays without running its JavaScript. Only the
/// gallery embeds the design; the client sees ordinary game cards and local image paths.</summary>
internal sealed class ConceptLibrary
{
    private readonly GameCard[] _games;
    private readonly LibraryPreferences _preferences;
    private readonly ModuleSurface _catalogSurface;
    private readonly ModuleSurface _extensionsSurface;

    public ConceptLibrary(TempDirectory assets)
    {
        using var stream = typeof(ConceptLibrary).Assembly.GetManifestResourceStream("Rook.html")
            ?? throw new InvalidDataException("Missing embedded desktop concept.");
        using var reader = new StreamReader(stream);
        var html = reader.ReadToEnd();
        using var images = ReadArray(",images=", ";");
        using var games = ReadArray("const games=", ".map(");
        using var art = ReadArray("art:", "[i],installed:");
        using var missing = ReadArray("installed:!", ".includes(");
        using var pins = ReadArray("prefs={pins:", ",favs:");
        using var favorites = ReadArray(",favs:", ",folders:");
        using var collections = ReadArray(",folders:", ",visible:");
        var notInstalled = missing.RootElement.EnumerateArray().Select(value => value.GetInt32()).ToHashSet();
        int[] daysAgo = [0, 1, 3, 5, 6, 7, 9, 12];
        var today = DateTime.Today;
        // Transparent export of lookoutArt()'s masked vector from the concept.
        var logo = assets.File("lookout.png");
        using (var source = typeof(ConceptLibrary).Assembly.GetManifestResourceStream("Lookout.png")!)
        using (var output = File.Create(logo))
            source.CopyTo(output);
        var start = html.IndexOf("const presentations={", StringComparison.Ordinal);
        var end = html.IndexOf("\n};", start, StringComparison.Ordinal);
        var contributions = html[start..end].Split('\n').Skip(1)
            .Select(line => line.Trim().Split(':', 2))
            .ToDictionary(parts => int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture), parts => parts[1]);
        _games = new GameCard[games.RootElement.GetArrayLength()];
        for (var index = 0; index < _games.Length; index++)
        {
            var game = games.RootElement[index];
            var id = $"eco:concept{index}";
            var installed = !notInstalled.Contains(index);
            var label = game[1].GetString()!;
            var seconds = game[2].GetInt64() * 3600;
            var played = new DateTimeOffset(today.AddDays(-(index < daysAgo.Length ? daysAgo[index] : 30 + index)));
            var image = images.RootElement[art.RootElement[index].GetInt32()].GetString()!;
            var path = assets.File($"cover-{index}.jpg");
            File.WriteAllBytes(path, Convert.FromBase64String(image[(image.IndexOf(',') + 1)..]));
            var contribution = contributions.GetValueOrDefault(index, string.Empty);
            var lettering = Field(contribution, "lettering");
            var edition = Field(contribution, "edition");
            var instance = contribution.Contains("variants:craft.map(", StringComparison.Ordinal);
            var variants = contribution.IndexOf("variants:[", StringComparison.Ordinal);
            _games[index] = WorkspaceTestData.Card(id, game[0].GetString(), ready: installed,
                installState: installed ? LauncherGameInstallState.Installed : LauncherGameInstallState.NotInstalled,
                instances: instance ?
                [
                    new LauncherInstanceView("main", label, id, "1.21.4", true, true, false, null),
                    new LauncherInstanceView("vanilla", "Vanilla", id, "1.21.5", false, true, false, null),
                    new LauncherInstanceView("friends", "With friends", id, "1.20.1", false, true, false, null),
                ] : variants < 0 ? [] : Choices(id, contribution[(variants + "variants:".Length)..]),
                steps: [new GameReadinessStep("Installed", installed)]) with
            {
                Summary = installed ? "Ready to launch." : "Install game files to play.",
                Image = new ImageRef(ImageRole.Generic, path),
                Branding = contribution.StartsWith("lookoutArt()", StringComparison.Ordinal)
                    ? new() { Logo = new(ImageRole.Emblem, logo) }
                    : lettering is null ? null : new() { Lettering = lettering },
                Source = edition ?? label,
                Stats = seconds == 0 ? null : new(id, seconds, 1, played, played, seconds, seconds, [], false, 0),
            };
        }
        // The concept's legacy favorites and folders now live in the module-supplied catalog;
        // pins remain local shell layout preferences.
        var favoriteIndices = favorites.RootElement.EnumerateArray()
            .Select(index => index.GetInt32()).ToHashSet();
        var catalogCollections = collections.RootElement.EnumerateArray()
            .Select(row => new SurfaceCollection(row[0].GetString()!, CanonicalKeys(row[1])))
            .ToArray();
        var catalogGames = _games.Select((game, index) => new SurfaceGame(
            Canonical(index),
            game.GameId,
            game.DisplayName,
            favoriteIndices.Contains(index),
            false)
        {
            Image = game.Image,
            Branding = game.Branding,
        }).ToArray();
        _catalogSurface = new ModuleSurface("library.catalog", "Library", [])
        {
            Version = 1,
            Catalog = new SurfaceCatalog(catalogGames, catalogCollections),
        };
        using var moduleRows = ReadArray("const modules=", ";");
        var sections = new List<SurfaceSection>();
        for (var index = 0; index < moduleRows.RootElement.GetArrayLength(); index++)
        {
            var module = moduleRows.RootElement[index];
            var name = module[0].GetString()!;
            var sectionId = name.ToLowerInvariant().Replace(' ', '-');
            var items = module[3].EnumerateArray()
                .Select(entry => entry.GetInt32())
                .Select(gameIndex =>
                {
                    var game = _games[gameIndex];
                    return new SurfaceItem(
                        sectionId + ":" + Canonical(gameIndex),
                        game.DisplayName,
                        game.Source,
                        game.GameId);
                })
                .ToArray();
            sections.Add(new SurfaceSection(sectionId, name, items));
        }
        // An ordinary navigable surface built from the concept's module pages.
        _extensionsSurface = new ModuleSurface("gallery.extensions", "Extensions", sections)
        {
            Mounts =
            [
                new SurfaceMount("open", SurfaceSlots.Sidebar) { HiddenByDefault = true },
                new SurfaceMount("quick", SurfaceSlots.AppBar)
                {
                    HiddenByDefault = true,
                    Glyph = new SurfaceGlyph("Layers")
                    {
                        Outline = "M12 2 L22 8 L12 14 L2 8 Z",
                        Detail = "M2 13 L12 19 L22 13", Lift = 2,
                    },
                },
                new SurfaceMount("shelf", SurfaceSlots.Group) { SectionId = sections[0].Id, HiddenByDefault = true },
            ],
        };
        _preferences = new LibraryPreferences
        {
            Sort = "recent",
            Descending = true,
            Pins = Keys(pins.RootElement),
        };

        static string? Field(string entry, string key)
        {
            var prefix = key + ":'";
            var offset = entry.IndexOf(prefix, StringComparison.Ordinal);
            if (offset < 0) return null;
            offset += prefix.Length;
            return entry[offset..entry.IndexOf('\'', offset)];
        }

        static LauncherInstanceView[] Choices(string id, string value)
        {
            var end = value.IndexOf("]]", StringComparison.Ordinal) + 2;
            using var choices = JsonDocument.Parse(value[..end].Replace('\'', '"'));
            return choices.RootElement.EnumerateArray().Select((choice, i) => new LauncherInstanceView(
                $"choice-{i}", choice[0].GetString()!, id, choice[1].GetString(), i == 0, true, false, null)).ToArray();
        }

        string[] Keys(JsonElement indices) => indices.EnumerateArray()
            .Select(index => "game:" + _games[index.GetInt32()].GameId).ToArray();

        string[] CanonicalKeys(JsonElement indices) => indices.EnumerateArray()
            .Select(index => Canonical(index.GetInt32())).ToArray();

        static string Canonical(int index) => "concept:" + index;

        JsonDocument ReadArray(string prefix, string suffix)
        {
            var marker = html.IndexOf(prefix + "[", StringComparison.Ordinal);
            var start = marker + prefix.Length;
            var end = html.IndexOf("]" + suffix, start, StringComparison.Ordinal);
            if (marker < 0 || end < 0)
                throw new InvalidDataException($"Expected an array after '{prefix}' in design/Rook.html.");
            return JsonDocument.Parse(html[start..(end + 1)].Replace('\'', '"'));
        }
    }

    public (LibraryPreferences Library, LayoutPreferences Layout) Configure(ScriptedApplicationApi api, string mode)
    {
        var cards = _games;
        var catalogSurface = _catalogSurface;
        if (mode == "discover")
        {
            cards = _games.Where(game => game.Ready).ToArray();
            var offers = _games.Where(game => !game.Ready).Select(game => new ModuleOffer(
                game.GameId[4..], "1.0.0", "game", game.DisplayName, $"Game integration for {game.Source}.",
                false, false, "games", [game.Source!], [], [], "https://example.invalid/preview", new string('a', 64),
                "MIT", null, "Gallery", false, null, false)).ToArray();
            api.QueryModuleRegistry = (_, _) => Task.FromResult(new ModuleRegistryPage(offers, null, "gen-1", 0,
                "epoch-1", "Gallery", "Preview catalog", WorkspaceTestData.At, WorkspaceTestData.At.AddDays(1),
                false, null, [], 0));
        }
        var modules = new[] { "sharing", "netplay", "notes" }.Select(id => new ModuleInfo(
            id, "1.0.0", "provider", "bundled", "in-process", "manifest", "/modules", "/modules/" + id,
            id + ".dll", id + ".dll", true, "verified", [], [], [], [])).ToArray();
        var audit = new ModuleAuditSummary(true, [], [], "none", "gallery", "", 0);
        api.QueryModules = (_, _) => Task.FromResult(new ModulesPage(modules, null, "gen-1", 0, "epoch-1",
            "strict", "/modules", ["/modules"], audit, [], [], false, WorkspaceTestData.At));
        api.GetModule = (id, _) => Task.FromResult(new ModuleDetail(modules.Single(m => m.Id == id),
            "strict", audit, [], false, "gen-1", 0) { DaemonEpoch = "epoch-1" });
        if (mode == "discover")
        {
            // Discover's preview omits games without files; keep the catalog consistent with the
            // returned cards while preserving the remaining entries' order and flags.
            var installed = cards.Select(game => game.GameId).ToHashSet(StringComparer.Ordinal);
            var games = catalogSurface.Catalog!.Games
                .Where(game => installed.Contains(game.GameId))
                .ToArray();
            var canonical = games.Select(game => game.Id).ToHashSet(StringComparer.Ordinal);
            var collections = catalogSurface.Catalog.Collections
                .Select(collection => collection with
                {
                    Members = collection.Members.Where(canonical.Contains).ToArray(),
                })
                .ToArray();
            catalogSurface = catalogSurface with
            {
                Catalog = new SurfaceCatalog(games, collections),
            };
        }
        var surfaceStore = new MutableSurfaceCatalog(catalogSurface);
        api.EditSurface = surfaceStore.EditAsync;
        api.GetOverview = (_, _) => Task.FromResult(WorkspaceTestData.Snapshot(
            cards,
            surfaces: [surfaceStore.Current, _extensionsSurface]));
        api.GetGame = (id, _) => Task.FromResult(cards.Single(game => game.GameId == id));
        var stamp = new StateStamp("gen-1", 0, "epoch-1");
        api.QueryTargets = (query, _) =>
        {
            var card = cards.Single(game => game.GameId == query.GameId);
            GameTarget[] choices = card.Instances.Count == 0
                ? [WorkspaceTestData.Target(card.GameId, "main", active: true)]
                : card.Instances.Select(instance => GameTargetProjection.FromInstance(instance, card.DisplayName)).ToArray();
            return Task.FromResult(WorkspaceTestData.Page(choices, null, stamp));
        };
        api.PreviewLaunch = (command, _) => Task.FromResult(WorkspaceTestData.LaunchPlan(canApply: false) with
        {
            Effects = [new Effect(EffectKind.Process, $"game:{command.GameId}/target:{command.TargetId}")],
            SubjectId = command.TargetId,
            Caveat = "Design preview only. Launch requires a connected daemon.",
        });
        api.QueryCheckpoints = (_, _) => Task.FromResult(WorkspaceTestData.Page<GameTargetCheckpoint>([], null, stamp));
        api.QueryContentProfiles = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentProfile>([], null, stamp));
        api.QueryContentUpdates = (_, _) => Task.FromResult(WorkspaceTestData.Page<ContentUpdateStatus>([], null, stamp));
        api.GetDeploymentState = (query, _) => Task.FromResult(WorkspaceTestData.Deployment(query.InstanceId));
        api.GetLastInstanceDiagnostics = static (_, _, _) => Task.FromResult<InstanceDiagnosticsReport?>(null);
        return (_preferences with
        {
            Layout = mode is "below" or "flat" or "discover" or "extensions" ? "grid" : mode,
            FlatGrid = mode is "flat" or "below",
            CaptionsBelow = mode == "below",
        }, new LayoutPreferences
        {
            VisibilityOverrides = mode == "extensions"
                ? ["surface:gallery.extensions/quick", "surface:gallery.extensions/shelf"]
                : [],
        });
    }
}
