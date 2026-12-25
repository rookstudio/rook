using System.Windows.Input;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Rook.Desktop.Core.State;

namespace Rook.Desktop.Sdk;

/// <summary>Shared catalog and launch intents. A target query is owned by its caller;
/// requesting a review never bypasses the host's confirmation and consent flow.</summary>
public sealed record LibraryPresentationContext(
    ILibraryCatalog Library,
    Func<string, PagedFeed<GameTarget>> LaunchTargets,
    Action<LaunchCommand, GameTarget, Func<bool>> ReviewLaunch,
    Action<string> AddInstance);

/// <summary>Current unfiltered catalog. Enumerate on the UI thread during refresh.</summary>
public interface ILibraryCatalog
{
    /// <summary>All games with a workspace, including games that still need setup or installation.</summary>
    IEnumerable<ILibraryGame> Games { get; }
    /// <summary>Installed rows regardless of the management screen's active filters.</summary>
    IEnumerable<ILibraryGame> GamesOnDisk { get; }
    /// <summary>User collections in display order.</summary>
    IEnumerable<ILibraryFolder> Collections { get; }
    /// <summary>Test a row key for membership in a named collection.</summary>
    bool Contains(string collection, string key);
    /// <summary>Request a favorite change through the shared catalog.</summary>
    void ToggleFavorite(string key);
    /// <summary>Open the management screen at the library root with an optional search.</summary>
    void ShowLibrary(string? search = null);
    /// <summary>Open the shared entry point for adding games to the library.</summary>
    void AddGames();
}

/// <summary>Identity and display text for a user collection.</summary>
public interface ILibraryFolder
{
    /// <summary>Selection key distinct from built-in scopes.</summary>
    string Scope { get; }
    /// <summary>Collection name used for membership queries.</summary>
    string Name { get; }
}

/// <summary>Shared row projection. A presentation can hold a selection without moving the
/// shell's current game or copying artwork and localized labels into a second catalog.</summary>
public interface ILibraryGame
{
    /// <summary>Stable catalog row key, not necessarily the game id.</summary>
    string Key { get; }
    /// <summary>Title including any user alias.</summary>
    string DisplayName { get; }
    /// <summary>Product data when the row has a backing game.</summary>
    GameCard? Card { get; }
    /// <summary>Preferred cover or fallback seed.</summary>
    ImageRef? Artwork { get; }
    /// <summary>Whether the catalog reports a local installation, including one needing repair.</summary>
    bool HasFiles { get; }
    /// <summary>Shared favorite membership.</summary>
    bool IsFavorite { get; }
    /// <summary>Whether the game currently has a live session.</summary>
    bool Running { get; }
    /// <summary>Owning store or source label.</summary>
    string? Source { get; }
    /// <summary>Compact readiness label.</summary>
    string Status { get; }
    /// <summary>Last recorded session, if known.</summary>
    DateTimeOffset? LastPlayed { get; }
    /// <summary>Total recorded play time in seconds.</summary>
    long Seconds { get; }
    /// <summary>Formatted total duration.</summary>
    string PlayTime { get; }
    /// <summary>Formatted local calendar distance to the last session.</summary>
    string WhenPlayed { get; }
    /// <summary>Navigate to this game's workspace.</summary>
    ICommand OpenCommand { get; }
}
