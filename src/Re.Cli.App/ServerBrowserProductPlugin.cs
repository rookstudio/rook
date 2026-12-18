using Re.Abi;
using Re.Application;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>A platform-wide server browser over every installed game's <see cref="IServerBrowser"/>.
/// It never names a game and never starts a process; a game contributes the source, the platform
/// contributes the command and the neutral payload.</summary>
[Payload(typeof(LauncherServerBrowserList))]
[Command("re.platform/servers", Summary = "Browse servers from installed games",
    Description =
        "Reads the server browsers installed game modules contribute. Use --game to narrow the "
        + "list and --search/--favorites to filter it. This reads the module's own cache; it does "
        + "not install, launch or connect.",
    Examples = new[] { "rl servers", "rl servers --game eco:example --search carp" })]
internal sealed class ServerBrowserCommand(ServerBrowserSource source)
    : ICommand<ServerBrowserInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ServerBrowserInput input, IExecutionContext context, CancellationToken ct)
    {
        var query = new ServerBrowserQuery(
            input.Search,
            input.Favorites,
            Math.Clamp(input.Limit, 1, 500));
        var servers = new List<LauncherServerBrowserView>();
        var warnings = new List<string>();
        var seenWarnings = new HashSet<string>(StringComparer.Ordinal);
        void AddWarning(string? warning)
        {
            if (string.IsNullOrWhiteSpace(warning) || !seenWarnings.Add(warning))
                return;
            warnings.Add(warning);
        }

        var browsers = input.Game is { Length: > 0 }
            ? source.Browsers.List().Where(browser => string.Equals(
                browser.GameId, input.Game, StringComparison.OrdinalIgnoreCase)).ToArray()
            : source.Browsers.List().ToArray();
        if (browsers.Length == 0)
        {
            var message = input.Game is { Length: > 0 }
                ? $"No installed game provides a server browser for '{input.Game}'."
                : "No installed game provides a server browser.";
            return new ProductCommandResult(
                false,
                [new ResultField("Error", message)],
                new LauncherServerBrowserList([], message))
            {
                Error = new ProductError("servers.unavailable", message),
            };
        }

        foreach (var browser in browsers)
        {
            try
            {
                var result = await browser.ListAsync(query, ct).ConfigureAwait(false);
                if (result is null)
                {
                    AddWarning($"{browser.GameId}: browser returned no result");
                    continue;
                }
                foreach (var server in result.Servers ?? [])
                {
                    if (server is null)
                    {
                        AddWarning($"{browser.GameId}: browser returned a null server entry");
                        continue;
                    }
                    servers.Add(server with { CanJoin = browser is IServerBrowserJoin });
                }
                foreach (var warning in result.Warnings ?? [])
                    AddWarning(warning);
                if (result.Next is { Length: > 0 } next)
                    AddWarning(next);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                AddWarning($"{browser.GameId}: {exception.Message}");
            }
        }

        var payload = new LauncherServerBrowserList(servers, warnings.Count == 0 ? null : warnings[0])
        {
            Warnings = warnings.ToArray(),
        };
        var fields = new List<ResultField>
        {
            new("Servers", servers.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)),
        };
        foreach (var warning in warnings)
            fields.Add(new ResultField("Warning", warning));
        foreach (var server in servers)
        {
            fields.Add(new ResultField(
                "Server",
                $"{server.Name} — {server.Address}"
                + (server.Players is { } players ? $" — {players}" : string.Empty)
                + (server.Favorite ? " ★" : string.Empty)));
        }
        return new ProductCommandResult(true, fields, payload);
    }
}

internal sealed record ServerBrowserInput(
    [property: Option("--game", help: "Only query this game's browser.")]
    string? Game = null,
    [property: Option("--search", help: "Substring match on name, address or description.")]
    string? Search = null,
    [property: Flag("--favorites", help: "Only show favorites.")]
    bool Favorites = false,
    [property: Option("--limit", help: "Maximum rows per browser.")]
    int Limit = 100);

/// <summary>Resolves how a surface would join one server through the game's own join resolver. It
/// returns the exact next command and never starts a process itself.</summary>
[Payload(typeof(LauncherServerJoin))]
[Command("re.platform/servers.join", Summary = "Resolve a server join command",
    Description =
        "Asks the selected game's server browser to resolve a join plan for one server. It "
        + "returns the exact next command and never launches or downloads anything itself. A game "
        + "that cannot join servers is refused with servers.join-unavailable.",
    Examples = new[]
    {
        "rl servers join --game eco:example --server demo --confirm",
        "rl servers join --game eco:example --server demo --confirm --allow-download --accept-policy",
    })]
internal sealed class ServerBrowserJoinCommand(ServerBrowserSource source)
    : ICommand<ServerBrowserJoinInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        ServerBrowserJoinInput input, IExecutionContext context, CancellationToken ct)
    {
        var browser = ResolveBrowser(source.Browsers, input.Game, out var refusal);
        if (browser is null)
            return refusal!;
        if (browser is not IServerBrowserJoin join)
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinUnavailable,
                $"'{browser.GameId}' cannot resolve a server join command.",
                $"rl servers --game {browser.GameId}");
        }
        if (string.IsNullOrWhiteSpace(input.Server))
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinUnknown,
                "Pass --server with a server id from 'rl servers'.",
                $"rl servers --game {browser.GameId}");
        }

        var request = new ServerBrowserJoinRequest(
            browser.GameId,
            input.Server.Trim(),
            string.IsNullOrWhiteSpace(input.Address) ? null : input.Address.Trim(),
            input.Confirm,
            input.AllowDownload,
            input.AcceptPolicy);
        LauncherServerJoin? plan;
        try
        {
            plan = await join.ResolveJoinAsync(request, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (ServerBrowserException exception)
        {
            var code = exception.Code is { Length: > 0 } declared
                && declared.StartsWith("servers.", StringComparison.Ordinal)
                ? declared
                : ServerBrowserErrorCodes.JoinRefused;
            return Refusal(code, exception.Message, $"rl servers --game {browser.GameId}");
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinRefused,
                exception.Message,
                $"rl servers --game {browser.GameId}");
        }

        if (plan is null)
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinRefused,
                $"'{browser.GameId}' returned no join plan.",
                $"rl servers --game {browser.GameId}");
        }
        if (!string.Equals(plan.GameId, browser.GameId, StringComparison.OrdinalIgnoreCase))
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinRefused,
                $"'{browser.GameId}' returned a join plan for game '{plan.GameId}'.",
                $"rl servers --game {browser.GameId}");
        }
        if (plan.Command is null || string.IsNullOrWhiteSpace(plan.Command.Route))
        {
            return Refusal(
                ServerBrowserErrorCodes.JoinRefused,
                $"'{browser.GameId}' returned a join plan with no command route.",
                $"rl servers --game {browser.GameId}");
        }

        var next = plan.Command.ToCommandLine();
        var fields = new List<ResultField>
        {
            new("Game", plan.GameId),
            new("Server", plan.ServerId),
            new("Subject", $"{plan.SubjectKind}:{plan.SubjectId}"),
            new("Next", next),
        };
        if (!string.IsNullOrWhiteSpace(plan.Summary))
            fields.Add(new ResultField("Summary", plan.Summary));
        return new ProductCommandResult(true, fields, plan);
    }

    private static IServerBrowser? ResolveBrowser(
        ServerBrowserRegistry browsers,
        string? gameId,
        out ProductCommandResult? refusal)
    {
        var all = browsers.List();
        if (!string.IsNullOrWhiteSpace(gameId))
        {
            var named = all.FirstOrDefault(browser => string.Equals(
                browser.GameId, gameId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (named is not null)
            {
                refusal = null;
                return named;
            }
            refusal = Refusal(
                ServerBrowserErrorCodes.JoinUnavailable,
                $"No installed game provides a server browser for '{gameId}'.",
                $"rl servers --game {gameId.Trim()}");
            return null;
        }

        if (all.Count == 1)
        {
            refusal = null;
            return all[0];
        }
        refusal = all.Count == 0
            ? Refusal(
                ServerBrowserErrorCodes.JoinUnavailable,
                "No installed game provides a server browser.",
                "rl servers")
            : Refusal(
                ServerBrowserErrorCodes.JoinUnavailable,
                "Several games provide a server browser; pass --game to choose one.",
                "rl servers");
        return null;
    }

    private static ProductCommandResult Refusal(string code, string message, string next) =>
        new(
            false,
            [
                new ResultField("Error code", code),
                new ResultField("Error", message),
                new ResultField("Next", next),
            ])
        {
            Error = new ProductError(code, message, next),
        };
}

internal sealed record ServerBrowserJoinInput(
    [property: Option("--game", help: "Game whose browser resolves the join; inferred when one browser exists.")]
    string? Game = null,
    [property: Option("--server", help: "Server id from 'rl servers'.", required: true)]
    string Server = "",
    [property: Option("--address", help: "Server address when the adapter needs one.")]
    string? Address = null,
    [property: Flag("--confirm", help: "Acknowledge the join policy for this server.")]
    bool Confirm = false,
    [property: Flag("--allow-download", help: "Allow content downloads the server requires.",
        Effect = ParamEffect.Network)]
    bool AllowDownload = false,
    [property: Flag("--accept-policy", help: "Accept the server's published rules.")]
    bool AcceptPolicy = false);

internal sealed class ServerBrowserProductPlugin(ServerBrowserRegistry browsers) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.servers");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new ServerBrowserSource(browsers));
        builder.AddCommand<ServerBrowserCommand, ServerBrowserInput, ProductCommandResult>();
        builder.AddCommand<ServerBrowserJoinCommand, ServerBrowserJoinInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed record ServerBrowserSource(ServerBrowserRegistry Browsers);
