namespace Re.Product;

/// <summary>Ordered slots, not executable view factories. Content and Extensions each expand
/// into zero or more pages for the current target.</summary>
public enum GameWorkspacePage
{
    /// <summary>Target picker, readiness, actions and checkpoints.</summary>
    Targets,
    /// <summary>The selected content profile's categories and catalogs.</summary>
    Content,
    /// <summary>Enabled game tabs from every applicable module, in user order.</summary>
    Extensions,
    /// <summary>Host-owned diagnostics and launch preview.</summary>
    Advanced,
}

/// <summary>Preferred density for browsing targets.</summary>
public enum GameShelfStyle
{
    /// <summary>Artwork above the name.</summary>
    Tiles,
    /// <summary>Small emblem beside the name and summary.</summary>
    Compact,
}

/// <summary>Host-rendered fallback art for a target or package.</summary>
public enum GameEmblemStyle
{
    /// <summary>Stacked sheets.</summary>
    Layers,
    /// <summary>Isometric terrain.</summary>
    Terrain,
}

/// <summary>A group-by choice. Key reads a target fact, $version or $detail.</summary>
public sealed record GameTargetGrouping(string Key, string Title);

/// <summary>One creation option. The name is always collected separately. Choices map wire
/// values to labels; without choices the input is text. SeedKey reads a target value just like
/// grouping. WhenSet names an earlier nonblank option; a hidden option is never submitted.
/// EmptyLabel names the omitted choice. The game must still validate every request.</summary>
public sealed record GameCreationField(
    string Key,
    string Label,
    bool Required = false,
    string? SeedKey = null,
    IReadOnlyDictionary<string, string>? Choices = null,
    string? WhenSet = null,
    string? EmptyLabel = null);

/// <summary>One archive format a game can import into a new target. This is a declaration of
/// support, not permission: the platform still validates the exact local selected path, the
/// game's target rules and the caller's explicit effect grants.</summary>
public sealed record GameArchiveImport(
    string Label,
    IReadOnlyList<string> Extensions,
    bool Downloads = false);

/// <summary>Game-owned presentation preferences. Neither the layout nor its labels authorize
/// actions. Target rules, content capabilities and module grants remain authoritative.</summary>
public sealed record GameWorkspaceLayout(string HomeTitle, GameTargetKind TargetKind)
{
    /// <summary>Preferred page order. Omitted slots remain accessible after these slots.</summary>
    public IReadOnlyList<GameWorkspacePage> Pages { get; init; } = [];
    /// <summary>Preferred target arrangement.</summary>
    public GameShelfStyle Shelf { get; init; }
    /// <summary>Presentation of search results, independent of the target picker.</summary>
    public GameShelfStyle Catalog { get; init; }
    /// <summary>Fallback art for this workspace.</summary>
    public GameEmblemStyle Emblem { get; init; }
    /// <summary>First choice is the initial grouping. Empty means a flat shelf.</summary>
    public IReadOnlyList<GameTargetGrouping> Groupings { get; init; } = [];
    /// <summary>Display facts, $version or $detail, in reading order for Desktop and Play.</summary>
    public IReadOnlyList<string> SubtitleKeys { get; init; } = [];
    /// <summary>Options accepted when creating a target of the declared kind.</summary>
    public IReadOnlyList<GameCreationField> CreateFields { get; init; } = [];
    /// <summary>Declared local archive import support, or null when the game cannot import.</summary>
    public GameArchiveImport? Import { get; init; }
}
