using Respect.Avalonia.UI;

namespace Rook.Desktop.Sdk;

/// <summary>One host-approved module entry for a game's Library or Play context menu. The
/// label is the module-supplied placement title; running it opens the matching workspace tab
/// or the owning surface section through normal shell navigation.</summary>
public sealed record GameMenuEntry(string Label, Action Open, GlyphKind Icon);

/// <summary>Shell host surface consumed by Library and Play menus to append module-supplied
/// contextual entries for a game. Entries already honor layout visibility and user ordering.</summary>
public interface IGameMenuHost
{
    /// <summary>Returns enabled module entries matching this canonical game id, in layout order.</summary>
    IReadOnlyList<GameMenuEntry> GameMenuEntries(string gameId);
}
