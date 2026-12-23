namespace Rook.Desktop.Core.Navigation;

/// <summary>Closed set of semantic shell destinations. Routes carry stable identifiers only and
/// contain no toolkit-specific view types.</summary>
public abstract record ShellRoute;

/// <summary>The home overview of games and account summary.</summary>
public sealed record OverviewRoute : ShellRoute;

/// <summary>One installed game's workspace.</summary>
public sealed record GameRoute(string GameId) : ShellRoute;

/// <summary>The hosted operations list and details.</summary>
public sealed record OperationsRoute : ShellRoute;

/// <summary>One game instance's content profile workspace.</summary>
public sealed record GameContentRoute(string GameId, string InstanceId) : ShellRoute;

/// <summary>Desktop and product settings.</summary>
public sealed record SettingsRoute : ShellRoute;

/// <summary>Doctor and diagnostic report surface.</summary>
public sealed record DiagnosticsRoute : ShellRoute;

/// <summary>Installed modules and catalog surface (reserved for the typed modules slice).</summary>
public sealed record ModulesRoute : ShellRoute;

/// <summary>Installed games library and search surface.</summary>
public sealed record LibraryRoute : ShellRoute;

/// <summary>One version 1 ordinary module-supplied surface screen.</summary>
public sealed record SurfaceRoute(string SurfaceId) : ShellRoute;

/// <summary>Discover surface for signed registry game offers and advisory suggestions.</summary>
public sealed record DiscoverRoute : ShellRoute;

/// <summary>Encodes semantic routes as stable preference tokens and parses them back.</summary>
public static class ShellRouteCodec
{
    /// <summary>Serializes a route to its preference token.</summary>
    public static string ToToken(ShellRoute route)
    {
        ArgumentNullException.ThrowIfNull(route);
        return route switch
        {
            OverviewRoute => "overview",
            OperationsRoute => "operations",
            SettingsRoute => "settings",
            DiagnosticsRoute => "diagnostics",
            ModulesRoute => "modules",
            LibraryRoute => "library",
            DiscoverRoute => "discover",
            SurfaceRoute surface => "surface:" + Uri.EscapeDataString(Require(surface.SurfaceId, "surface id")),
            GameRoute game => "game:" + Uri.EscapeDataString(Require(game.GameId, "game id")),
            GameContentRoute content => "game-content:"
                + Uri.EscapeDataString(Require(content.GameId, "game id"))
                + ":"
                + Uri.EscapeDataString(Require(content.InstanceId, "instance id")),
            _ => throw new ArgumentException(
                $"Unsupported shell route '{route.GetType().Name}'.", nameof(route)),
        };
    }

    /// <summary>Parses a preference token. Unknown, malformed or empty tokens return false so the
    /// caller can fall back to Overview with an explicit diagnostic.</summary>
    public static bool TryParse(string? token, out ShellRoute route)
    {
        route = new OverviewRoute();
        if (string.IsNullOrWhiteSpace(token))
            return false;
        try
        {
            switch (token)
            {
                case "overview":
                    route = new OverviewRoute();
                    return true;
                case "operations":
                    route = new OperationsRoute();
                    return true;
                case "settings":
                    route = new SettingsRoute();
                    return true;
                case "diagnostics":
                    route = new DiagnosticsRoute();
                    return true;
                case "modules":
                    route = new ModulesRoute();
                    return true;
                case "library":
                    route = new LibraryRoute();
                    return true;
                case "discover":
                    route = new DiscoverRoute();
                    return true;
            }

            if (token.StartsWith("surface:", StringComparison.Ordinal))
            {
                var surfaceId = Uri.UnescapeDataString(token["surface:".Length..]);
                if (string.IsNullOrWhiteSpace(surfaceId))
                    return false;
                route = new SurfaceRoute(surfaceId);
                return true;
            }
            if (token.StartsWith("game:", StringComparison.Ordinal))
            {
                var gameId = Uri.UnescapeDataString(token["game:".Length..]);
                if (string.IsNullOrWhiteSpace(gameId))
                    return false;
                route = new GameRoute(gameId);
                return true;
            }
            if (token.StartsWith("game-content:", StringComparison.Ordinal))
            {
                var rest = token["game-content:".Length..];
                var separator = rest.IndexOf(':', StringComparison.Ordinal);
                if (separator <= 0 || separator == rest.Length - 1)
                    return false;
                var gameId = Uri.UnescapeDataString(rest[..separator]);
                var instanceId = Uri.UnescapeDataString(rest[(separator + 1)..]);
                if (string.IsNullOrWhiteSpace(gameId) || string.IsNullOrWhiteSpace(instanceId))
                    return false;
                route = new GameContentRoute(gameId, instanceId);
                return true;
            }
            return false;
        }
        catch (UriFormatException)
        {
            return false;
        }
    }

    private static string Require(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new ArgumentException($"A route requires a non-empty {name}.", name);
        return value;
    }
}
