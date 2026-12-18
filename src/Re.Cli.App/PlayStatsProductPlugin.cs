using System.Globalization;
using System.Text;
using System.Text.Json;
using Re.Abi;
using Re.Application.Play;
using Re.Cli.UiKit;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Product;
using Re.Vocab.Core;

namespace Re.Cli.App;

/// <summary>Registers the durable play-time components, the <c>rl stats</c> surface and the daemon
/// reconciler. The plugin is core, but it names no game: every row comes from a launch boundary.</summary>
internal sealed class PlayStatsProductPlugin(
    IPlayStats stats,
    IPlayTracker tracker,
    bool daemon = false,
    IExternalPlaySessions? externalSessions = null) : IPlugin
{
    internal static readonly PluginId Id = new("re.platform.playstats");

    private CancellationTokenSource? _loopCts;
    private Task? _loop;

    public void Configure(IPluginBuilder builder)
    {
        PlayStatsComponents.Register(builder);
        builder.Export(_ => new PlayStatsCommandSource(stats));
        builder.Export<IPlayStats>(_ => stats);
        builder.Export<IPlayTracker>(_ => tracker);
        builder.AddCommand<StatsSummaryCommand, StatsSummaryInput, ProductCommandResult>();
        builder.AddCommand<StatsGameCommand, StatsGameInput, ProductCommandResult>();
        builder.AddCommand<StatsSessionsCommand, StatsSessionsInput, ProductCommandResult>();
        builder.AddCommand<StatsCurrentCommand, StatsCurrentInput, ProductCommandResult>();
        builder.AddCommand<StatsExportCommand, StatsExportInput, ProductCommandResult>();
        builder.AddCommand<StatsClearCommand, StatsClearInput, ProductCommandResult>();
        builder.AddCommand<StatsShareCommand, StatsShareInput, ProductCommandResult>();
        builder.AddCommand<StatsRepairCommand, StatsRepairInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct)
    {
        if (!daemon)
            return Task.CompletedTask;
        _loopCts = CancellationTokenSource.CreateLinkedTokenSource(context.Lifetime);
        _loop = ReconcileLoopAsync(_loopCts.Token);
        return Task.CompletedTask;
    }

    public async Task DeactivateAsync(CancellationToken ct)
    {
        _loopCts?.Cancel();
        if (_loop is not null)
        {
            try
            {
                await _loop.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        _loopCts?.Dispose();
        _loopCts = null;
        _loop = null;
    }

    private async Task ReconcileLoopAsync(CancellationToken ct)
    {
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
            while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false))
            {
                try
                {
                    await stats.ReconcileAsync(ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception)
                {
                    // A transient store failure must not stop the daemon's reconciler.
                }

                if (externalSessions is ExternalPlaySessionRunner runner)
                {
                    try
                    {
                        await runner.ReconcileAsync(ct).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch (Exception)
                    {
                        // External process evidence is observability; a failed read is retried.
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>The play-time source a command resolves from its plugin's container.</summary>
public sealed record PlayStatsCommandSource(IPlayStats Stats);

/// <summary>Global play-time summary: totals, today/week/month, games and live sessions.</summary>
[Payload(typeof(PlayStatsSummary))]
[Command("re.platform/stats.summary", Summary = "Show play time and activity", Execution = CommandExecution.ReadOnly,
    Description =
        "Reads the local play-time ledger: total time, today/week/month, every game aggregate and "
        + "the sessions still running. Nothing is uploaded and no game module is queried.",
    Examples = new[] { "rl stats summary", "rl --json stats summary" })]
internal sealed class StatsSummaryCommand(PlayStatsCommandSource source)
    : ICommand<StatsSummaryInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsSummaryInput input, IExecutionContext context, CancellationToken ct)
    {
        var summary = await source.Stats.SummaryAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Total", PlayText.Playtime(summary.TotalSeconds)),
            new("Today", PlayText.Playtime(summary.TodaySeconds)),
            new("Week", PlayText.Playtime(summary.WeekSeconds)),
            new("Month", PlayText.Playtime(summary.MonthSeconds)),
            new("Games", summary.GameCount.ToString(CultureInfo.InvariantCulture)),
            new("Sessions", summary.SessionCount.ToString(CultureInfo.InvariantCulture)),
        };
        var totals = new TableSection(fields.Select(field => field.Label).ToArray(),
            [fields.Select(field => new PresentedValue(field.Value,
                field.Label == "Total" ? Emphasis.Accent : Emphasis.Neutral)).ToArray()]) { Title = "Play time" };
        if (summary.Running.Count > 0)
        {
            fields.Add(new ResultField("Running", string.Join(
                ", ",
                summary.Running.Select(session => session.GameName))));
        }

        var rows = summary.Games
            .OrderByDescending(game => game.TotalSeconds)
            .Select(game => (IReadOnlyList<PresentedValue>)
            [
                new(game.GameName, Emphasis.Info),
                new(PlayText.Playtime(game.TotalSeconds)),
                new(game.SessionCount.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                new(game.LastPlayedAt is { } last ? PlayText.When(last) : "never", Emphasis.Muted),
            ])
            .ToList();
        var sections = new List<PresentationSection> { totals };
        if (summary.Running.Count > 0)
        {
            sections.Add(new FieldsSection(summary.Running.Select(session =>
                PresentedField.Of(
                    session.GameName,
                    $"{session.InstanceName ?? "default"} · {PlayText.Elapsed(session)}",
                    Emphasis.Positive)).ToArray())
            {
                Title = "Running now",
            });
        }

        if (rows.Count > 0)
        {
            sections.Add(new TableSection(["Game", "Playtime", "Sessions", "Last played"], rows)
            {
                Title = "By game",
            });
        }
        else
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("", "No play time recorded yet.", Emphasis.Muted),
            ]));
        }

        return new RichProductResult(true, fields, new PresentationView(sections), summary);
    }
}

/// <summary>One game's play-time aggregate and instance breakdown.</summary>
[Payload(typeof(GameStats))]
[Command("re.platform/stats.game", Summary = "Show one game's play time", Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl stats game eco:example", "rl --json stats game library:example" })]
internal sealed class StatsGameCommand(PlayStatsCommandSource source)
    : ICommand<StatsGameInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsGameInput input, IExecutionContext context, CancellationToken ct)
    {
        var game = await source.Stats.GetGameAsync(input.Game.Trim(), ct).ConfigureAwait(false);
        if (game is null)
        {
            return ProductCommandResult.Refusal(
                "stats.game-missing",
                $"No play time was recorded for '{input.Game}'.");
        }

        var fields = new List<ResultField>
        {
            new("Game", game.GameName),
            new("Playtime", PlayText.Playtime(game.TotalSeconds)),
            new("Sessions", game.SessionCount.ToString(CultureInfo.InvariantCulture)),
            new("First played", game.FirstPlayedAt is { } first ? PlayText.When(first) : "never"),
            new("Last played", game.LastPlayedAt is { } last ? PlayText.When(last) : "never"),
            new("Last session", PlayText.Playtime(game.LastSessionSeconds)),
            new("Longest session", PlayText.Playtime(game.LongestSessionSeconds)),
        };
        if (game.CurrentSession is { } current)
            fields.Add(new ResultField("Running", PlayText.Elapsed(current)));
        var rows = game.Instances
            .OrderByDescending(instance => instance.TotalSeconds)
            .Select(instance => (IReadOnlyList<PresentedValue>)
            [
                new(instance.InstanceName, Emphasis.Info),
                new(PlayText.Playtime(instance.TotalSeconds)),
                new(instance.SessionCount.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
                new(instance.LastPlayedAt is { } last ? PlayText.When(last) : "never", Emphasis.Muted),
            ])
            .ToList();
        var sections = new List<PresentationSection>
        {
            new FieldsSection(fields.Select(field => PresentedField.Of(field.Label, field.Value)).ToArray())
            {
                Title = game.GameName,
            },
        };
        if (rows.Count > 0)
            sections.Add(new TableSection(["Instance", "Playtime", "Sessions", "Last played"], rows)
            {
                Title = "Instances",
            });
        return new RichProductResult(true, fields, new PresentationView(sections), game);
    }
}

/// <summary>Retained session history, newest first.</summary>
[Payload(typeof(PlaySessionList))]
[Command("re.platform/stats.sessions", Summary = "List play sessions", Execution = CommandExecution.ReadOnly,
    Examples = new[]
    {
        "rl stats sessions --limit 20",
        "rl stats sessions --game eco:example",
    })]
internal sealed class StatsSessionsCommand(PlayStatsCommandSource source)
    : ICommand<StatsSessionsInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsSessionsInput input, IExecutionContext context, CancellationToken ct)
    {
        DateTimeOffset? since = null;
        if (!string.IsNullOrWhiteSpace(input.Since))
        {
            if (!DateTimeOffset.TryParse(
                input.Since,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal,
                out var parsed))
            {
                return ProductCommandResult.Refusal(
                    "stats.invalid-since",
                    "--since must be an ISO-8601 date or timestamp.");
            }

            since = parsed;
        }

        var list = await source.Stats.SessionsAsync(
            new PlaySessionQuery(input.Game, since, input.Limit ?? 50),
            ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Sessions", list.Sessions.Count.ToString(CultureInfo.InvariantCulture)),
        };
        var rows = list.Sessions.Select(session => (IReadOnlyList<PresentedValue>)
        [
            new(session.GameName, Emphasis.Info),
            new(session.InstanceName ?? "default", Emphasis.Muted),
            new(PlayText.When(session.StartedAt), Emphasis.Muted),
            new(PlayText.Playtime(session.DurationSeconds)),
            new(session.State, session.Running ? Emphasis.Positive : Emphasis.Muted),
        ]).ToList();
        var sections = new List<PresentationSection>();
        if (rows.Count > 0)
            sections.Add(new TableSection(
                ["Game", "Instance", "Started", "Duration", "State"], rows)
            {
                Title = "Sessions",
            });
        else
            sections.Add(new FieldsSection([PresentedField.Of("Sessions", "No sessions recorded.")])
            {
                Title = "Sessions",
            });
        return new RichProductResult(true, fields, new PresentationView(sections), list);
    }
}

/// <summary>Live play sessions.</summary>
[Payload(typeof(PlaySessionList))]
[Command("re.platform/stats.current", Summary = "Show what is running now", Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl stats current", "rl --json stats current" })]
internal sealed class StatsCurrentCommand(PlayStatsCommandSource source)
    : ICommand<StatsCurrentInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsCurrentInput input, IExecutionContext context, CancellationToken ct)
    {
        var running = await source.Stats.RunningAsync(ct).ConfigureAwait(false);
        var fields = new List<ResultField>
        {
            new("Running", running.Count.ToString(CultureInfo.InvariantCulture)),
        };
        if (running.Count == 0)
            fields.Add(new ResultField("Detail", "No game session is running."));
        var rows = running.Select(session => (IReadOnlyList<PresentedValue>)
        [
            new(session.GameName, Emphasis.Info),
            new(session.InstanceName ?? "default", Emphasis.Muted),
            new(PlayText.Elapsed(session), Emphasis.Positive),
            new(session.Source, Emphasis.Muted),
        ]).ToList();
        var sections = new List<PresentationSection>();
        if (rows.Count > 0)
            sections.Add(new TableSection(["Game", "Instance", "Elapsed", "Source"], rows)
            {
                Title = "Running now",
            });
        else
            sections.Add(new FieldsSection([PresentedField.Of("Running", "No game session is running.")])
            {
                Title = "Running now",
            });
        return new RichProductResult(
            true, fields, new PresentationView(sections), new PlaySessionList(running));
    }
}

/// <summary>Exports the local ledger as JSON.</summary>
[Payload(typeof(PlayStatsExportView))]
[Command("re.platform/stats.export", Summary = "Export play time as JSON", Execution = CommandExecution.Standard,
    Description =
        "Writes the summary and retained sessions to one JSON file. The export is local and "
        + "contains no credentials or machine paths.",
    Examples = new[] { "rl stats export --out ~/rook-playtime.json" })]
internal sealed class StatsExportCommand(PlayStatsCommandSource source)
    : ICommand<StatsExportInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsExportInput input, IExecutionContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(input.Out))
        {
            return ProductCommandResult.Refusal(
                "stats.export-path",
                "Pass --out with the JSON file to write.");
        }

        var path = Path.GetFullPath(input.Out);
        var summary = await source.Stats.SummaryAsync(ct).ConfigureAwait(false);
        var sessions = await source.Stats.SessionsAsync(
            new PlaySessionQuery(Limit: 1_000), ct).ConfigureAwait(false);
        var document = new
        {
            schemaVersion = 1,
            exportedAt = DateTimeOffset.UtcNow,
            summary,
            sessions = sessions.Sessions,
        };
        var directory = Path.GetDirectoryName(path) ?? ".";
        if (OutputPathGuard.IsSymbolicDirectory(directory))
            throw new PathSafetyException($"'{directory}' is a symbolic link.");
        using var set = new ConfinedFileSet(directory);
        set.Write(
            Path.GetFileName(path),
            Encoding.UTF8.GetBytes(JsonSerializer.Serialize(
                document,
                new JsonSerializerOptions(JsonSerializerDefaults.Web)
                {
                    WriteIndented = true,
                })));
        await set.CommitAsync(ct).ConfigureAwait(false);
        var view = new PlayStatsExportView(
            path,
            sessions.Sessions.Count,
            summary.GameCount);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Exported", path),
                new ResultField("Sessions", view.Sessions.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Games", view.Games.ToString(CultureInfo.InvariantCulture)),
            ],
            view);
    }
}

/// <summary>Clears the local ledger after an explicit confirmation.</summary>
[Payload(typeof(PlayStatsClearView))]
[Command("re.platform/stats.clear", Summary = "Delete local play-time history", Execution = CommandExecution.Standard,
    Examples = new[] { "rl stats clear --yes" })]
internal sealed class StatsClearCommand(PlayStatsCommandSource source)
    : ICommand<StatsClearInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsClearInput input, IExecutionContext context, CancellationToken ct)
    {
        var summary = await source.Stats.SummaryAsync(ct).ConfigureAwait(false);
        var view = new PlayStatsClearView(summary.SessionCount, summary.GameCount);
        if (!input.Yes)
        {
            return new RichProductResult(
                true,
                [
                    new ResultField("Action", "clear play-time history"),
                    new ResultField("Games", view.Games.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Sessions", view.Sessions.ToString(CultureInfo.InvariantCulture)),
                    new ResultField("Consent", "Re-run with --yes to delete."),
                ],
                PresentationView.Detail("Clear play time", [
                    PresentedField.Of("Games", view.Games.ToString(CultureInfo.InvariantCulture)),
                    PresentedField.Of("Sessions", view.Sessions.ToString(CultureInfo.InvariantCulture)),
                    PresentedField.Of("Consent", "Re-run with --yes to delete.", Emphasis.Warning),
                ]),
                view);
        }

        await source.Stats.ClearAsync(ct).ConfigureAwait(false);
        return new RichProductResult(
            true,
            [
                new ResultField("Cleared", "play-time history"),
                new ResultField("Games", view.Games.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Sessions", view.Sessions.ToString(CultureInfo.InvariantCulture)),
            ],
            PresentationView.Detail("Play time cleared", [
                PresentedField.Of("Games", view.Games.ToString(CultureInfo.InvariantCulture)),
                PresentedField.Of("Sessions", view.Sessions.ToString(CultureInfo.InvariantCulture)),
                PresentedField.Of("Detail", "The local ledger is empty.", Emphasis.Muted),
            ]),
            view);
    }
}

/// <summary>Typed machine payload of <c>stats share</c>.</summary>
internal sealed record PlayStatsSharePayload(string Card, int Games, int Sessions);

/// <summary>Typed machine payload of <c>stats repair</c>.</summary>
internal sealed record PlayStatsRepairPayload(int Reconciled);

/// <summary>Prints a compact share card without uploading anything.</summary>
[Payload(typeof(PlayStatsSharePayload))]
[Command("re.platform/stats.share", Summary = "Copy a play-time card",
    Execution = CommandExecution.ReadOnly,
    Examples = new[] { "rl stats share" })]
internal sealed class StatsShareCommand(PlayStatsCommandSource source)
    : ICommand<StatsShareInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsShareInput input, IExecutionContext context, CancellationToken ct)
    {
        var summary = await source.Stats.SummaryAsync(ct).ConfigureAwait(false);
        var top = summary.Games
            .OrderByDescending(game => game.TotalSeconds)
            .Take(3)
            .Select(game => $"{game.GameName} {PlayText.Playtime(game.TotalSeconds)}");
        var card = $"Rook · {PlayText.Playtime(summary.TotalSeconds)} played"
            + (top.Any() ? " · " + string.Join(", ", top) : string.Empty);
        return new ProductCommandResult(
            true,
            [
                new ResultField("Card", card),
                new ResultField("Games", summary.GameCount.ToString(CultureInfo.InvariantCulture)),
                new ResultField("Sessions", summary.SessionCount.ToString(CultureInfo.InvariantCulture)),
            ],
            new PlayStatsSharePayload(card, summary.GameCount, summary.SessionCount));
    }
}

/// <summary>Finalizes sessions whose process or owner disappeared.</summary>
[Payload(typeof(PlayStatsRepairPayload))]
[Command("re.platform/stats.repair", Summary = "Reconcile abandoned play sessions",
    Execution = CommandExecution.Standard,
    Description =
        "Closes sessions whose process or launching child is gone. The daemon runs the same "
        + "reconciler every thirty seconds; this command is the manual repair path.",
    Examples = new[] { "rl stats repair" })]
internal sealed class StatsRepairCommand(PlayStatsCommandSource source)
    : ICommand<StatsRepairInput, ProductCommandResult>
{
    public async Task<ProductCommandResult> HandleAsync(
        StatsRepairInput input, IExecutionContext context, CancellationToken ct)
    {
        var changed = await source.Stats.ReconcileAsync(ct).ConfigureAwait(false);
        return new ProductCommandResult(
            true,
            [new ResultField("Reconciled", changed.ToString(CultureInfo.InvariantCulture))],
            new PlayStatsRepairPayload(changed));
    }
}

internal sealed record StatsSummaryInput();

internal sealed record StatsGameInput(
    [property: Argument("game", help: "Stable game id, such as eco:example or library:example.")]
    string Game);

internal sealed record StatsSessionsInput(
    [property: Option("--game", help: "Only sessions for this game id.")] string? Game = null,
    [property: Option("--limit", help: "Maximum rows, up to 1000.")] int? Limit = null,
    [property: Option("--since", help: "ISO-8601 date or timestamp.")] string? Since = null);

internal sealed record StatsCurrentInput();

internal sealed record StatsExportInput(
    [property: Option("--out", help: "JSON file to write.")] string? Out = null);

internal sealed record StatsClearInput(
    [property: Flag("--yes", help: "Delete the local ledger without a preview.")] bool Yes = false);

internal sealed record StatsShareInput();

internal sealed record StatsRepairInput();

internal static class PlayText
{
    internal static string Playtime(long seconds)
    {
        var safe = Math.Max(0, seconds);
        var hours = safe / 3600;
        var minutes = safe % 3600 / 60;
        return hours > 0 ? $"{hours}h {minutes}m" : $"{minutes}m";
    }

    internal static string Elapsed(PlaySession session) =>
        Playtime(Math.Max(0, (long)(DateTimeOffset.UtcNow - session.StartedAt).TotalSeconds));

    internal static string When(DateTimeOffset value) =>
        value.ToLocalTime().ToString("u", CultureInfo.InvariantCulture);
}
