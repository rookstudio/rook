using Re.Product;
using Re.Product.Api;

namespace Rook.Desktop.Core.GameWorkspace;

/// <summary>One resolved destination. Keys are independent of labels and user ordering.</summary>
public readonly record struct WorkspacePage(string Key, string Title);

/// <summary>Combines the game's preferences with live capabilities. Desktop and Play use
/// the same target projection, without asking either presentation to interpret game facts.</summary>
public static class GameWorkspaceComposer
{
    private static readonly GameWorkspacePage[] Defaults = Enum.GetValues<GameWorkspacePage>();

    /// <summary>Expand each slot once. Missing slots cannot hide another provider or recovery.</summary>
    public static IReadOnlyList<WorkspacePage> Pages(GameWorkspaceLayout? layout, string homeTitle,
        bool hasContent, IReadOnlyList<ContentCategory> categories, IEnumerable<WorkspacePage> extensions)
    {
        var pages = new List<WorkspacePage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Add(WorkspacePage page)
        {
            if (seen.Add(page.Key)) pages.Add(page);
        }
        var order = layout?.Pages is { Count: > 0 } custom ? custom.Concat(Defaults).Distinct() : Defaults;
        foreach (var slot in order)
        {
            switch (slot)
            {
                case GameWorkspacePage.Targets:
                    Add(new("", homeTitle));
                    break;
                case GameWorkspacePage.Content when hasContent:
                    Add(new("content", categories.FirstOrDefault()?.Title ?? "Content"));
                    foreach (var category in categories.Skip(1))
                        if (category.Kind != categories[0].Kind)
                            Add(new("content:" + category.Kind, category.Title));
                    break;
                case GameWorkspacePage.Extensions:
                    foreach (var extension in extensions) Add(extension);
                    break;
                case GameWorkspacePage.Advanced:
                    Add(new("tools", "Advanced"));
                    break;
            }
        }
        return pages;
    }

    /// <summary>Only display data may be read. An absent seed is not a request option.</summary>
    public static string Value(GameTarget? target, string? key) => target is null ? "" : key switch
    {
        null or "" => "",
        "$version" => target.Version ?? "",
        "$detail" => target.Detail ?? "",
        _ => target.Facts.GetValueOrDefault(key) ?? "",
    };

    /// <summary>Summary shared by tiles, picker, toolbar and controller menus.</summary>
    public static string Subtitle(GameWorkspaceLayout? layout, GameTarget target) =>
        layout?.SubtitleKeys is { Count: > 0 } keys
            ? string.Join("  ·  ", keys.Select(key => Value(target, key)).Where(value => !string.IsNullOrWhiteSpace(value)))
            : target.Version ?? "";

    /// <summary>A game-provided picker choice, not a user-created target or a legacy alias.</summary>
    public static bool IsLaunchMode(GameTarget target) =>
        target.Kind == GameTargetKind.Global && Value(target, "launch.mode") == "builtin";

    /// <summary>Keep declared modes even when blocked so the picker can explain why.</summary>
    public static IReadOnlyList<GameTarget> Shelf(GameWorkspaceLayout? layout, IReadOnlyList<GameTarget> targets)
    {
        if (layout is null || !targets.Any(t => t.Kind != layout.TargetKind)) return targets;
        bool OnShelf(GameTarget t) => t.Kind == layout.TargetKind || IsLaunchMode(t)
            || t.Kind == GameTargetKind.Global && CanPlay(layout, t);
        return targets.Any(OnShelf) ? targets.Where(OnShelf).ToArray() : targets;
    }

    /// <summary>Declaring a workspace does not turn a stored, inactive profile into a runner.</summary>
    public static bool CanPlay(GameWorkspaceLayout? layout, GameTarget target) => layout is null && !IsLaunchMode(target)
        || target.HasCapability(GameTargetCapabilities.Launch) && !string.IsNullOrWhiteSpace(Value(target, "launch.kind"));

    /// <summary>Use the same module-selected identity and launch label on both game surfaces.</summary>
    public static string PlayLabel(GameTarget? target) =>
        target?.Facts.GetValueOrDefault("launch.label") is { Length: > 0 } label ? label : "Play";

    /// <summary>Never send a profile id as an account.</summary>
    public static LaunchCommand Command(GameTarget target, GameCard? game) =>
        new(target.GameId, target.Id, IdentityId: target.Facts.GetValueOrDefault("launch.identity")
            ?? (game?.SelectedIdentity is { Kind: not LauncherIdentityKinds.Profile } account ? account.Id : null),
            Offline: target.Facts.GetValueOrDefault("launch.offline") == "true");
}
