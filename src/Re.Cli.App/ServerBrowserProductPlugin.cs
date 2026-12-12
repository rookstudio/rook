using Re.Abi;
using Re.Application;
using Re.Contracts.Commands;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>A platform-wide server browser over every installed game's <see cref="IServerBrowser"/>.
/// It never names a game and never starts a process; a game contributes the source, the platform
/// contributes the command and the neutral payload.</summary>
[Command("re.platform/servers", Summary = "Browse servers from installed games",
    PayloadType = "LauncherServerBrowserList",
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
        var browsers = input.Game is { Length: > 0 }
            ? source.Browsers.List().Where(browser => string.Equals(
                browser.GameId, input.Game, StringComparison.OrdinalIgnoreCase)).ToArray()
            : source.Browsers.List().ToArray();
        if (browsers.Length == 0)
        {
            return new ProductCommandResult(
                false,
                [new ResultField("Error", input.Game is { Length: > 0 }
                    ? $"No installed game provides a server browser for '{input.Game}'."
                    : "No installed game provides a server browser.")]);
        }

        foreach (var browser in browsers)
        {
            try
            {
                var result = await browser.ListAsync(query, ct).ConfigureAwait(false);
                if (result is null)
                {
                    warnings.Add($"{browser.GameId}: browser returned no result");
                    continue;
                }
                foreach (var server in result.Servers ?? [])
                {
                    if (server is null)
                    {
                        warnings.Add($"{browser.GameId}: browser returned a null server entry");
                        continue;
                    }
                    servers.Add(server);
                }
                if (result.Next is { Length: > 0 })
                    warnings.Add(result.Next);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                warnings.Add($"{browser.GameId}: {exception.Message}");
            }
        }

        var payload = new LauncherServerBrowserList(servers, warnings.Count == 0 ? null : warnings[0]);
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

internal sealed class ServerBrowserProductPlugin(ServerBrowserRegistry browsers) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.servers");

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => new ServerBrowserSource(browsers));
        builder.AddCommand<ServerBrowserCommand, ServerBrowserInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

internal sealed record ServerBrowserSource(ServerBrowserRegistry Browsers);
