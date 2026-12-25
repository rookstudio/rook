using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.Core.Common;
using Rook.Desktop.Core.State;
using Rook.Desktop.Core.GameWorkspace;
using Rook.Desktop.Sdk;

namespace Rook.Desktop.Play;

internal sealed record PlayGroup(string Key, string Name, GlyphKind Icon, ILibraryGame[] Games, bool Direct);

/// <summary>The last tile is always an exit to Library, including empty searches.</summary>
public sealed record PlayTile(ILibraryGame? Game)
{
    /// <summary>Accessible tile label.</summary>
    public string Name => Game?.DisplayName ?? "Library";
    /// <summary>Whether the tile has game artwork.</summary>
    public bool HasGame => Game is not null;
}

/// <summary>Play uses the unfiltered library snapshot. Browsing does not change Library filters,
/// the workspace selection or the daemon's active launch target.</summary>
public sealed class PlayScreenViewModel : ObservableObject
{
    private readonly ILibraryCatalog _library;
    private readonly Func<string, PagedFeed<GameTarget>> _launchTargets;
    private readonly Action<LaunchCommand, GameTarget, Func<bool>> _reviewLaunch;
    private readonly Action<string> _addInstance;
    private bool _needsInstance;
    private readonly Dictionary<string, string> _remembered = new();
    private readonly Dictionary<string, string> _choices = new();
    private CancellationTokenSource? _loading;
    private string? _query;
    private string? _groupKey;
    private ILibraryGame[] _games = [];
    internal readonly List<PlayGroup> Groups = [];
    internal PlayGroup Group => Groups.First(g => g.Key == _groupKey);
    internal bool Searching => _query is not null;
    internal string? QueryText => _query;
    internal int Index { get; private set; }
    internal PlayTile[] Tiles { get; private set; } = [];
    internal GameTarget[] Options { get; private set; } = [];
    internal event Action? ShelfChanged;
    internal event Action? SelectionChanged;

    internal PlayScreenViewModel(LibraryPresentationContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _library = context.Library;
        _launchTargets = context.LaunchTargets;
        _reviewLaunch = context.ReviewLaunch;
        _addInstance = context.AddInstance;
    }

    /// <summary>The last selected game remains visible when moving to the Library tile.</summary>
    public ILibraryGame? Current { get; private set; }
    /// <summary>Current explicit launch choice or the daemon's active target.</summary>
    public GameTarget? Target { get; private set; }
    internal GameWorkspaceLayout? Layout => Current?.Card?.Capabilities?.Workspace;
    /// <summary>Game-supplied details for the selected launch option.</summary>
    public string OptionDetail => Target is null ? "" : GameWorkspaceComposer.Subtitle(Layout, Target);
    /// <summary>Whether an actual choice exists.</summary>
    public bool HasOptions => Options.Length > 1 && Current?.Running == false;
    /// <summary>Whether the primary action has a game.</summary>
    public bool HasGame => Current is not null;
    /// <summary>Controller action for the focused tile, not necessarily the hero.</summary>
    public string AcceptLabel => IsEmpty ? "Add games" : Index == Tiles.Length - 1 ? "Library" : Primary;
    /// <summary>The whole library is empty, not just a filtered shelf.</summary>
    public bool IsEmpty => _games.Length == 0;
    /// <summary>Whether to show a recorded duration.</summary>
    public bool HasTime => Current?.Seconds > 0;
    /// <summary>Readable source for the game, falling back to its state when absent.</summary>
    public string Source => Presentation.SourceLabel(Current?.Source)
        ?? Current?.Status
        ?? string.Empty;
    /// <summary>When a duration exists without a timestamp, do not report the game as never played.</summary>
    public string LastSession => HasTime && Current?.LastPlayed is null ? "A long time ago" : Current?.WhenPlayed ?? string.Empty;
    /// <summary>Keep the action label stable while resolving an installed game's launch targets.</summary>
    public string Primary => Current?.Running == true ? "Running" :
        _needsInstance ? "Add instance" : GameWorkspaceComposer.PlayLabel(Target);
    /// <summary>Never act on the previous game's target while the new selection resolves.</summary>
    public bool CanAccept => Current is { Running: false } && _loading is null
        && (_needsInstance || Target is not null && Current.Card?.Capabilities?.CanLaunch != false);
    /// <summary>Missing artwork or an empty shelf is not a launch failure.</summary>
    public string EmptyTitle => Searching ? "No games found" : "No games in the library";
    /// <summary>Read-only target query failure.</summary>
    public string? TargetError { get; private set; }

    // A locally installed instance manager is useful even before the first game download.
    private static bool OnShelf(ILibraryGame game) => game.HasFiles
        || game.Card?.Capabilities is { ManagesInstall: true, Workspace.TargetKind: GameTargetKind.Instance };

    internal void Refresh()
    {
        _games = _library.Games.ToArray();
        if (IsEmpty) _query = null;
        var installed = _games.Where(OnShelf).ToArray();
        var cutoff = DateTime.Today.AddDays(-13);
        var played = installed.Where(g => g.LastPlayed.HasValue || g.Seconds > 0).OrderByDescending(g => g.LastPlayed).ToArray();
        Groups.Clear();
        Add("recent", "Recent", GlyphKind.Clock, played.Where(g => g.LastPlayed?.LocalDateTime >= cutoff).ToArray(), true);
        Add("favorites", "Favorites", GlyphKind.Star, _games.Where(g => g.IsFavorite).ToArray(), true);
        Add("installed", "Installed", GlyphKind.Library, installed, true);
        if (_games.Length != installed.Length)
            Add("all", "All games", GlyphKind.Gamepad, _games, true);
        Add("older", "Played before", GlyphKind.Timer, played.Where(g => g.LastPlayed is null || g.LastPlayed.Value.LocalDateTime < cutoff).ToArray());
        Add("new", "Never played", GlyphKind.Gamepad, installed.Where(g => g.LastPlayed is null && g.Seconds == 0).ToArray());
        foreach (var folder in _library.Collections)
            Add(folder.Scope, folder.Name, GlyphKind.Folder, _games.Where(g => _library.Contains(folder.Name, g.Key)).ToArray());
        if (!Groups.Any(g => g.Key == _groupKey))
            _groupKey = Groups[0].Key;
        Rebuild();

        void Add(string key, string label, GlyphKind icon, ILibraryGame[] games, bool direct = false)
        {
            if (games.Length != 0 || key == "installed" && _games.Length == 0)
                Groups.Add(new(key, label, icon, games, direct));
        }
    }

    internal void ChangeGroup(int delta) => SelectGroup(Groups[(Groups.IndexOf(Group) + delta + Groups.Count) % Groups.Count]);

    internal void SelectGroup(PlayGroup group)
    {
        _groupKey = group.Key;
        _query = null;
        Rebuild();
    }

    internal void Search(string? query)
    {
        _query = query?.Trim();
        Rebuild();
    }

    private void Rebuild()
    {
        var games = _query is { } query ? _games.Where(g => g.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray() : Group.Games;
        var key = Searching ? Current?.Key : _remembered.GetValueOrDefault(Group.Key);
        Tiles = new PlayTile[games.Length + 1];
        var index = 0;
        for (var i = 0; i < games.Length; i++)
        {
            Tiles[i] = new(games[i]);
            if (games[i].Key == key) index = i;
        }
        Tiles[^1] = new(null);
        Index = index;
        ShelfChanged?.Invoke();
        Choose(index);
    }

    internal void Choose(int index)
    {
        Index = Math.Clamp(index, 0, Tiles.Length - 1);
        var game = Tiles[Index].Game;
        if (game is not null && !Searching)
            _remembered[Group.Key] = game.Key;
        if (game is not null || Tiles.Length == 1)
        {
            if (!ReferenceEquals(Current, game))
            {
                ClearSelection();
                Current = game;
                if (game is { Running: false, Card: { } card } && OnShelf(game))
                    _ = LoadTargetsAsync(card.GameId);
            }
        }
        SelectionChanged?.Invoke();
        OnPropertyChanged(string.Empty);
    }

    private async Task LoadTargetsAsync(string id)
    {
        using var request = new CancellationTokenSource();
        _loading?.Cancel();
        _loading = request;
        try
        {
            await using var feed = _launchTargets(id);
            await feed.LoadFirstAsync(request.Token).ConfigureAwait(true);
            while (feed.HasMore && feed.Error is null && !request.IsCancellationRequested)
                await feed.LoadMoreAsync(request.Token).ConfigureAwait(true);
            if (request.IsCancellationRequested) return;
            TargetError = feed.Error?.Message;
            var layout = Layout;
            _needsInstance = TargetError is null && layout?.TargetKind == GameTargetKind.Instance
                && feed.Items is [{ Kind: GameTargetKind.Global, Installed: false, Rules.CanCreate: true } first]
                && first.GameId == id;
            Options = GameWorkspaceComposer.Shelf(layout, feed.Items)
                .Where(t => (t.Installed || t.Facts.ContainsKey("launch.prepare")) && t.GameId == id
                    && GameWorkspaceComposer.CanPlay(layout, t)).ToArray();
            Target = Options.FirstOrDefault(t => t.Id == _choices.GetValueOrDefault(id))
                ?? Options.FirstOrDefault(t => t.Active) ?? Options.FirstOrDefault();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(request, _loading))
            {
                _loading = null;
                OnPropertyChanged(string.Empty);
            }
        }
    }

    internal void Pick(GameTarget target)
    {
        if (!Options.Contains(target)) return;
        Target = target;
        _choices[target.GameId] = target.Id;
        OnPropertyChanged(string.Empty);
    }

    internal void Accept()
    {
        if (IsEmpty)
            _library.AddGames();
        else if (Index == Tiles.Length - 1)
            ShowLibrary();
        else if (CanAccept && Current?.Card is { } card)
        {
            if (_needsInstance) _addInstance(card.GameId);
            else if (Target is { } target)
            {
                _reviewLaunch(GameWorkspaceComposer.Command(target, card), target,
                    () => Current?.Card?.GameId == card.GameId && Target?.Id == target.Id);
            }
        }
    }

    internal void ShowLibrary(string? search = null) => _library.ShowLibrary(search);

    internal void ToggleFavorite(string key) => _library.ToggleFavorite(key);

    private void ClearSelection()
    {
        _loading?.Cancel();
        _loading = null;
        Current = null;
        Options = [];
        Target = null;
        _needsInstance = false;
        TargetError = null;
    }

    internal void Deactivate()
    {
        ClearSelection();
        _query = null;
        _games = [];
        Groups.Clear();
        Tiles = [];
        ShelfChanged?.Invoke();
        OnPropertyChanged(string.Empty);
    }
}
