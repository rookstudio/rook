using Re.Product;
using Re.Product.Api;
using Respect.Avalonia.UI;
using Rook.Desktop.Core.Actions;

namespace Rook.Desktop.App.ViewModels;

internal sealed record PlayGroup(string Key, string Name, GlyphKind Icon, LibraryRowViewModel[] Games, bool Direct);

/// <summary>The last tile is always an exit to Library, including empty searches.</summary>
public sealed record PlayTile(LibraryRowViewModel? Game)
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
    private readonly LibraryScreenViewModel _library;
    private readonly GameActionsViewModel _actions;
    private readonly Action<LaunchCommand> _launch;
    private readonly Dictionary<string, string> _remembered = new();
    private readonly Dictionary<string, string> _choices = new();
    private CancellationTokenSource? _loading;
    private string? _query;
    private string? _groupKey;
    private LibraryRowViewModel[] _installed = [];
    internal readonly List<PlayGroup> Groups = [];
    internal PlayGroup Group => Groups.First(g => g.Key == _groupKey);
    internal bool Searching => _query is not null;
    internal int Index { get; private set; }
    internal PlayTile[] Tiles { get; private set; } = [];
    internal GameTarget[] Options { get; private set; } = [];
    internal event Action? ShelfChanged;
    internal event Action? SelectionChanged;

    internal PlayScreenViewModel(LibraryScreenViewModel library, GameActionsViewModel actions, Action<LaunchCommand> launch)
    {
        _library = library;
        _actions = actions;
        _launch = launch;
    }

    /// <summary>The last selected game remains visible when moving to the Library tile.</summary>
    public LibraryRowViewModel? Current { get; private set; }
    /// <summary>Current explicit launch choice or the daemon's active target.</summary>
    public GameTarget? Target { get; private set; }
    /// <summary>Whether an actual choice exists.</summary>
    public bool HasOptions => Options.Length > 1 && Current?.Running == false;
    /// <summary>Whether the primary action has a game.</summary>
    public bool HasGame => Current is not null;
    /// <summary>Controller action for the focused tile, not necessarily the hero.</summary>
    public string AcceptLabel => Index == Tiles.Length - 1 ? "Library" : Primary;
    /// <summary>Whether to show a recorded duration.</summary>
    public bool HasTime => Current?.Seconds > 0;
    /// <summary>Source supplied by the game, with a neutral status when absent.</summary>
    public string Source => Current?.Source ?? Current?.Status ?? string.Empty;
    /// <summary>When a duration exists without a timestamp, do not report the game as never played.</summary>
    public string LastSession => HasTime && Current?.LastPlayed is null ? "A long time ago" : Current?.WhenPlayed ?? string.Empty;
    /// <summary>Primary action reflects real launch availability.</summary>
    public string Primary => Current?.Running == true ? "Running" : _loading is not null ? "Loading…" :
        Target is not null ? "Play" : "Open game";
    /// <summary>Missing artwork or an empty shelf is not a launch failure.</summary>
    public string EmptyTitle => Searching ? "No games found" : "No installed games";
    /// <summary>Read-only target query failure.</summary>
    public string? TargetError { get; private set; }

    internal void Refresh()
    {
        _installed = _library.GamesOnDisk.ToArray();
        var cutoff = DateTime.Today.AddDays(-13);
        var played = _installed.Where(g => g.LastPlayed.HasValue || g.Seconds > 0).OrderByDescending(g => g.LastPlayed).ToArray();
        Groups.Clear();
        Add("recent", "Recent", GlyphKind.Clock, played.Where(g => g.LastPlayed?.LocalDateTime >= cutoff).ToArray(), true);
        Add("favorites", "Favorites", GlyphKind.Star, _installed.Where(g => g.IsFavorite).ToArray(), true);
        Add("installed", "Installed", GlyphKind.Library, _installed, true);
        Add("older", "Played before", GlyphKind.Timer, played.Where(g => g.LastPlayed is null || g.LastPlayed.Value.LocalDateTime < cutoff).ToArray());
        Add("new", "Never played", GlyphKind.Gamepad, _installed.Where(g => g.LastPlayed is null && g.Seconds == 0).ToArray());
        foreach (var folder in _library.Collections)
            Add(folder.Scope, folder.Name, GlyphKind.Folder, _installed.Where(g => _library.Contains(folder.Name, g.Key)).ToArray());
        if (!Groups.Any(g => g.Key == _groupKey))
            _groupKey = Groups[0].Key;
        Rebuild();

        void Add(string key, string label, GlyphKind icon, LibraryRowViewModel[] games, bool direct = false)
        {
            if (games.Length != 0 || key == "installed")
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
        var games = _query is { } query ? _installed.Where(g => g.DisplayName.Contains(query, StringComparison.CurrentCultureIgnoreCase)).ToArray() : Group.Games;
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
                if (game is { Running: false, Card: { } card })
                    _ = LoadTargetsAsync(card.GameId);
            }
        }
        SelectionChanged?.Invoke();
        OnAllPropertiesChanged();
    }

    private async Task LoadTargetsAsync(string id)
    {
        using var request = _loading = new CancellationTokenSource();
        await using var feed = _actions.LaunchTargets(id);
        try
        {
            await feed.LoadFirstAsync(request.Token).ConfigureAwait(true);
            while (feed.HasMore && feed.Error is null && !request.IsCancellationRequested)
                await feed.LoadMoreAsync(request.Token).ConfigureAwait(true);
            if (request.IsCancellationRequested) return;
            TargetError = feed.Error?.Message;
            Options = feed.Items.Where(t => t.Installed && t.GameId == id).ToArray();
            Target = Options.FirstOrDefault(t => t.Id == _choices.GetValueOrDefault(id))
                ?? Options.FirstOrDefault(t => t.Active) ?? Options.FirstOrDefault();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(request, _loading))
            {
                _loading = null;
                OnAllPropertiesChanged();
            }
        }
    }

    internal void Pick(GameTarget target)
    {
        if (!Options.Contains(target)) return;
        Target = target;
        _choices[target.GameId] = target.Id;
        OnAllPropertiesChanged();
    }

    internal void Accept()
    {
        if (Index == Tiles.Length - 1)
            _library.SelectScopeCommand.Execute("all");
        else if (_loading is null && Current?.Card is { } card)
        {
            if (Target is null) Current.OpenCommand.Execute(null);
            else _launch(new LaunchCommand(card.GameId, Target.Id, IdentityId: card.SelectedIdentity?.Id));
        }
    }

    private void ClearSelection()
    {
        _loading?.Cancel();
        _loading = null;
        Current = null;
        Options = [];
        Target = null;
        TargetError = null;
    }

    internal void Deactivate()
    {
        ClearSelection();
        _query = null;
        _installed = [];
        Groups.Clear();
        Tiles = [];
        ShelfChanged?.Invoke();
        OnAllPropertiesChanged();
    }
}
