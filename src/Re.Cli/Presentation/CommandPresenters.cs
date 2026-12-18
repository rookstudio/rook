using System.Globalization;
using Re.Abi;
using Re.Application.Doctor;
using Re.Cli.Commands;
using Re.Cli.Commands.Product;
using Re.Host;
using Re.Product;
using Re.Product.Api;
using Re.Vocab.Core;
using Spectre.Console;

namespace Re.Cli;

/// <summary>Typed convenience base: the registry keys presenters by their result type and the
/// adapter dispatches the cast.</summary>
internal abstract class CliPresenter<T> : ICliPresenter where T : class
{
    public Type ResultType => typeof(T);

    public abstract ICliResult ToResult(T result);

    public abstract void Render(
        IAnsiConsole console, T result, ICliResult presented, CliRenderContext context);

    ICliResult ICliPresenter.ToResult(object result) => ToResult((T)result);

    void ICliPresenter.Render(
        IAnsiConsole console, object result, ICliResult presented, CliRenderContext context) =>
        Render(console, (T)result, presented, context);
}

internal sealed class ContainPresenter : CliPresenter<ContainOutput>
{
    public override ICliResult ToResult(ContainOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, ContainOutput result, ICliResult presented, CliRenderContext context)
    {
        var roots = result.WritableRoots.Select(root => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(root.Kind, Emphasis.Muted),
            new PresentedValue(root.Target, Emphasis.Accent),
            new PresentedValue(root.Custody.ToString(), CustodyEmphasis(root.Custody)),
        ]).ToList();
        var seals = result.SealedSubtrees.Select(seal => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(seal.Kind, Emphasis.Muted),
            new PresentedValue(seal.Prefix, Emphasis.Accent),
            new PresentedValue(seal.Reason),
            new PresentedValue(seal.Custody.ToString(), CustodyEmphasis(seal.Custody)),
        ]).ToList();
        RichViewRenderer.Render(console, new PresentationView(
        [
            new TableSection(["Kind", "Target", "Custody"], roots)
            {
                Title = $"Writable roots: {result.Subject}",
            },
            new TableSection(["Kind", "Protected prefix", "Reason", "Custody"], seals)
            {
                Title = "Sealed subtrees",
            },
        ]));
    }

    private static Emphasis CustodyEmphasis(Custody custody) => custody switch
    {
        Custody.Owned => Emphasis.Positive,
        Custody.Borrowed => Emphasis.Warning,
        _ => Emphasis.Info,
    };
}

internal sealed class EnumeratePresenter : CliPresenter<EnumerateOutput>
{
    public override ICliResult ToResult(EnumerateOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, EnumerateOutput result, ICliResult presented, CliRenderContext context) =>
        FactsRenderer.Write(console, [
            ("Kind", result.Kind),
            .. result.Entries.Select(entry => (entry.DisplayName,
                entry.Detail is null ? entry.Id : $"{entry.Id} — {entry.Detail}")),
            .. result.NextCursor is null ? [] : new[] { ("Next", result.NextCursor) },
        ], title: context.Summary);
}

internal sealed class KindsPresenter : CliPresenter<KindsOutput>
{
    public override ICliResult ToResult(KindsOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, KindsOutput result, ICliResult presented, CliRenderContext context)
    {
        var rows = result.Kinds.Select(kind => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(kind.Kind, Emphasis.Accent),
            new PresentedValue(
                kind.Aspects.Count == 0 ? "none" : string.Join(", ", kind.Aspects.Select(Verb)),
                Emphasis.Muted),
            new PresentedValue(
                kind.DescribesStorage ? "described" : "none",
                kind.DescribesStorage ? Emphasis.Positive : Emphasis.Muted),
        ]).ToList();
        RichViewRenderer.Render(console, new PresentationView(
        [
            new TableSection(["Kind", "Verbs", "Storage"], rows)
            {
                Title = "Subject kinds",
            },
        ]));
    }

    private static string Verb(string aspect) => aspect switch
    {
        "re.vocab/launchable@1" => "launch",
        "re.vocab/reconcilable@1" => "plan",
        "re.vocab/snapshotable@1" => "snapshot",
        "re.vocab/presentable@1" => "settings",
        "re.vocab/enumerable@1" => "list",
        _ => aspect,
    };
}

internal sealed class PluginListPresenter : CliPresenter<PluginListOutput>
{
    public override ICliResult ToResult(PluginListOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, PluginListOutput result, ICliResult presented, CliRenderContext context)
    {
        var rows = result.Plugins
            .Select(plugin => (IReadOnlyList<PresentedValue>)
            [
                new PresentedValue(StateGlyph(plugin.State), StateEmphasis(plugin.State)),
                new PresentedValue(plugin.Id.Value),
                new PresentedValue(plugin.State.ToString(), StateEmphasis(plugin.State)),
                new PresentedValue(plugin.Trust.ToString(), TrustEmphasis(plugin.Trust)),
            ])
            .ToList();
        var sections = new List<PresentationSection>
        {
            new TableSection([" ", "Id", "State", "Trust"], rows) { Title = "Plugins" },
        };
        if (result.Diagnostics is { Count: > 0 })
        {
            sections.Add(new FieldsSection(
                result.Diagnostics.Select(status => PresentedField.Of(
                    $"{status.Source.Value} · {status.Point.Value}",
                    $"{status.Verdict}: {status.ReasonCode}"
                    + (string.IsNullOrWhiteSpace(status.Reason) ? string.Empty : $" — {status.Reason}")))
                    .ToArray())
            {
                Title = "Refused contributions",
            });
        }
        RichViewRenderer.Render(console, new PresentationView(sections));
    }

    private static string StateGlyph(PluginState state) => state switch
    {
        PluginState.Active => "\u25cf",
        PluginState.Failed or PluginState.Quarantined => "\u2716",
        PluginState.Disabled => "\u00b7",
        _ => "\u25cb",
    };

    private static Emphasis StateEmphasis(PluginState state) => state switch
    {
        PluginState.Active => Emphasis.Positive,
        PluginState.Failed or PluginState.Quarantined => Emphasis.Negative,
        PluginState.Disabled => Emphasis.Muted,
        _ => Emphasis.Info,
    };

    private static Emphasis TrustEmphasis(TrustLevel trust) => trust switch
    {
        TrustLevel.Trusted => Emphasis.Positive,
        TrustLevel.Signed => Emphasis.Info,
        _ => Emphasis.Warning,
    };
}

internal sealed class PresentPresenter : CliPresenter<PresentOutput>
{
    public override ICliResult ToResult(PresentOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, PresentOutput result, ICliResult presented, CliRenderContext context)
    {
        var rows = result.Settings.Select(setting => (IReadOnlyList<PresentedValue>)
        [
            new PresentedValue(setting.Name, Emphasis.Accent),
            new PresentedValue(setting.Type, Emphasis.Muted),
            new PresentedValue(setting.Label),
            new PresentedValue(setting.Default ?? "none", Emphasis.Muted),
            new PresentedValue(
                setting.ReadOnly ? "read-only" : "editable",
                setting.ReadOnly ? Emphasis.Muted : Emphasis.Positive),
        ]).ToList();
        RichViewRenderer.Render(console, new PresentationView(
        [
            new TableSection(["Name", "Type", "Label", "Default", "Access"], rows)
            {
                Title = $"Settings: {result.Subject}",
            },
        ]));
    }
}

internal sealed class SnapshotDescribePresenter : CliPresenter<SnapshotDescribeOutput>
{
    public override ICliResult ToResult(SnapshotDescribeOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, SnapshotDescribeOutput result, ICliResult presented, CliRenderContext context)
    {
        var fields = new List<(string Label, string? Value)>
        {
            ("Kind", result.Kind),
            ("Subject", result.Subject),
            ("Restorable", result.Restorable ? "yes (byte-exact)" : "no"),
        };
        foreach (var target in result.Targets)
            fields.Add(("Covers", target));
        foreach (var exclusion in result.Excluded)
            fields.Add(("Excluded", $"{exclusion.Target} — {exclusion.Reason}"));
        if (result.Caveat is not null)
            fields.Add(("Caveat", result.Caveat));
        FactsRenderer.Write(console, fields, succeeded: true, context.Summary);
    }
}

internal sealed class SessionListPresenter : CliPresenter<SessionListOutput>
{
    public override ICliResult ToResult(SessionListOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, SessionListOutput result, ICliResult presented, CliRenderContext context)
    {
        var view = result.Sessions.Count == 0
            ? PresentationView.Detail("Process sessions", [
                PresentedField.Of("", "No running or retained process sessions."),
            ])
            : new PresentationView([
                new TableSection(
                    ["Session", "State", "PID", "Exit code"],
                    result.Sessions.OrderByDescending(row => row.State == "running")
                        .Select(row => (IReadOnlyList<PresentedValue>)
                        [
                            new(row.SessionId, Emphasis.Accent),
                            new(row.State, row.State switch
                            {
                                "running" => Emphasis.Positive,
                                "failed" => Emphasis.Negative,
                                _ => Emphasis.Muted,
                            }),
                            new(row.ProcessId?.ToString()),
                            new(row.ExitCode?.ToString()),
                        ]).ToList())
                {
                    Title = $"Process sessions ({result.Sessions.Count})",
                },
            ]);
        RichViewRenderer.Render(console, view);
    }
}

internal sealed class SessionShowPresenter : CliPresenter<SessionShowOutput>
{
    public override ICliResult ToResult(SessionShowOutput result) =>
        CliResult.Success(
            result,
            nextActions: result.Session is null
                ? [new NextAction("re.cli/session.list")]
                : null);

    public override void Render(
        IAnsiConsole console, SessionShowOutput result, ICliResult presented, CliRenderContext context)
    {
        if (result.Session is null)
        {
            SessionDisplay.RenderMissing(console, result.Error, context);
            return;
        }

        var details = new List<PresentedField>
        {
            PresentedField.Of("Session", result.Session.SessionId),
            PresentedField.Of("State", result.Session.State),
            PresentedField.Of("Pid", result.Session.ProcessId?.ToString() ?? "-"),
            PresentedField.Of("Exit code", result.Session.ExitCode?.ToString() ?? "-"),
            PresentedField.Of("Log", result.Session.OutputPath ?? "-"),
        };
        var sections = new List<PresentationSection>
        {
            new FieldsSection(details) { Title = "Process session" },
            SessionDisplay.Tail(result.Log),
        };
        RichViewRenderer.Render(console, new PresentationView(sections));
    }
}

internal sealed class SessionLogsPresenter : CliPresenter<SessionLogsOutput>
{
    public override ICliResult ToResult(SessionLogsOutput result) =>
        CliResult.Success(
            result,
            nextActions: result.Session is null
                ? [new NextAction("re.cli/session.list")]
                : null);

    public override void Render(
        IAnsiConsole console, SessionLogsOutput result, ICliResult presented, CliRenderContext context)
    {
        if (result.Session is null)
        {
            SessionDisplay.RenderMissing(console, result.Error, context);
            return;
        }

        RichViewRenderer.Render(console, new PresentationView([
            new FieldsSection([PresentedField.Of("Session", result.Session.SessionId)]),
            SessionDisplay.Tail(result.Log),
        ]));
    }
}

internal sealed class SessionStopPresenter : CliPresenter<SessionStopOutput>
{
    public override ICliResult ToResult(SessionStopOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, SessionStopOutput result, ICliResult presented, CliRenderContext context)
    {
        if (result.Session is null)
        {
            FactsRenderer.Write(
                console,
                [("Session", result.Error ?? "not found")],
                succeeded: true,
                context.Summary);
            return;
        }

        FactsRenderer.Write(console, [
            ("Session", result.Session.SessionId),
            ("Process", result.Stopped ? "stopped" : "not stopped"),
            ("Play session", result.PlaySessionFinished ? "finished as stopped" : "unchanged"),
        ], succeeded: true, context.Summary);
    }
}

internal static class SessionDisplay
{
    internal static void RenderMissing(
        IAnsiConsole console, string? error, CliRenderContext context)
    {
        var fields = new List<PresentedField>
        {
            PresentedField.Of("", error ?? "Session not found.", Emphasis.Warning),
        };
        if (context.NextCommands.Count > 0)
        {
            fields.Add(PresentedField.Of(
                "Next",
                NextActionResolver.Format(context.ApplicationName, context.NextCommands[0])));
        }
        RichViewRenderer.Render(console, PresentationView.Detail("Process session", fields));
    }

    internal static FieldsSection Tail(string? text) => new([
        PresentedField.Of("", string.IsNullOrEmpty(text) ? "No output captured." : text),
    ])
    {
        Title = "Log tail",
    };
}

internal sealed class PlanShowPresenter : CliPresenter<PlanShowOutput>
{
    public override ICliResult ToResult(PlanShowOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, PlanShowOutput result, ICliResult presented, CliRenderContext context)
    {
        var fields = new List<(string Label, string? Value)>
        {
            ("Kind", result.Kind),
            ("Subject", result.Subject),
            ("Stages", result.Stages.Count.ToString(CultureInfo.InvariantCulture)),
            ("Payload", $"{result.Stages.Sum(s => s.Bytes)} bytes carried in the plan"),
            ("Deduplication", result.Reflink ? "real (reflink)" : "copies (no reflink here)"),
        };
        foreach (var source in result.Sources)
            fields.Add(($"Reach ({source.Kind})", $"{source.Prefix} — {source.Purpose}"));
        if (result.Sources.Count > 0)
        {
            fields.Add(("Consent",
                "applying needs --allow-sources with the prefixes above, or 'all'; without it a "
                + "step reaching outside is refused before a packet moves"));
        }
        foreach (var stage in result.Stages)
        {
            fields.Add(($"Stage {stage.Stage}",
                stage.Refusals.Count > 0
                    ? $"REFUSED: {string.Join(", ", stage.Refusals)}"
                    : stage.Consent));
        }
        FactsRenderer.Write(console, fields, succeeded: true, context.Summary);
    }
}

internal sealed class PlanApplyPresenter : CliPresenter<PlanApplyOutput>
{
    public override ICliResult ToResult(PlanApplyOutput result)
    {
        if (result.Succeeded)
            return CliResult.Success(result);

        var details = new Dictionary<string, string>(StringComparer.Ordinal);
        if (result.Failed.Count > 0)
            details["failed"] = string.Join("; ", result.Failed);
        if (result.DeclinedStages.Count > 0)
            details["declinedStages"] = string.Join(",", result.DeclinedStages.Select(
                stage => stage.ToString(CultureInfo.InvariantCulture)));
        var (code, message) = result.Failed.Count > 0
            ? ("plan.apply.failed", "One or more plan steps failed.")
            : result.DeclinedStages.Count > 0
                ? ("plan.apply.unapproved",
                    "Some irreversible stages were not approved; re-run with --allow-irreversible to consent.")
                : ("plan.apply.incomplete", "The plan did not complete.");
        return CliResult.Failure(result, new ApiError(code, message, details));
    }

    public override void Render(
        IAnsiConsole console, PlanApplyOutput result, ICliResult presented, CliRenderContext context)
    {
        var fields = new List<(string Label, string? Value)>
        {
            ("Subject", $"{result.Subject} ({result.Kind})"),
            ("Outcome", result.Outcome),
            ("Applied", result.Applied.ToString(CultureInfo.InvariantCulture)),
            ("Skipped", $"{result.Skipped} (already satisfied)"),
        };
        if (result.Recovered.Count > 0)
            fields.Add(("Recovered", string.Join("; ", result.Recovered)));
        if (result.DeclinedStages.Count > 0)
        {
            fields.Add(("Not approved",
                $"stage(s) {string.Join(", ", result.DeclinedStages)} are irreversible — "
                + "re-run with --allow-irreversible to consent"));
        }
        if (result.UnconsentedSources.Count > 0)
        {
            fields.Add(("Not consented",
                string.Join(", ", result.UnconsentedSources)
                + " — re-run with --allow-sources to let this plan read from them"));
        }
        if (result.Failed.Count > 0)
            fields.Add(("Failed", string.Join("; ", result.Failed)));
        FactsRenderer.Write(console, fields, presented.Outcome == CliOutcome.Success, context.Summary);
    }
}

internal sealed class LaunchPresenter : CliPresenter<LaunchOutput>
{
    public override ICliResult ToResult(LaunchOutput result)
    {
        if (result.Succeeded)
            return CliResult.Success(result);

        if (result.Refusal is { } refusal)
        {
            var details = refusal.Next is { Length: > 0 } hint
                ? new Dictionary<string, string>(StringComparer.Ordinal) { ["hint"] = hint }
                : null;
            return CliResult.Failure(result, new ApiError(refusal.Code, refusal.Message, details));
        }

        var code = "launch.failed";
        var message = result.Error
            ?? (result.Approved && !result.Started
                ? "The launch did not start."
                : result.ExitCode is { } exit
                    ? $"The launched process exited with code {exit.ToString(CultureInfo.InvariantCulture)}."
                    : "The launch did not succeed.");
        var exitDetails = result.ExitCode is { } codeValue
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["exitCode"] = codeValue.ToString(CultureInfo.InvariantCulture),
            }
            : null;
        return CliResult.Failure(result, new ApiError(code, message, exitDetails));
    }

    public override void Render(
        IAnsiConsole console, LaunchOutput result, ICliResult presented, CliRenderContext context)
    {
        var fields = new List<(string Label, string? Value)>
        {
            ("Subject", $"{result.Subject} ({result.Kind})"),
            ("Approval", result.Approved ? "approved" : "not approved"),
            ("Process", !result.Started
                ? "not started"
                : result.Detached ? "running (detached)"
                    : result.Successful ? "completed successfully" : "failed"),
            ("Consent", result.Consent),
        };
        if (result.SessionId is not null)
            fields.Add(("Session", result.SessionId));
        if (result.Refusal is { } refusal)
        {
            fields.Add(("Refused", $"{refusal.Code}: {refusal.Message}"));
            if (refusal.Next is not null)
                fields.Add(("Next", refusal.Next));
        }
        else if (!result.Approved)
        {
            fields.Add(("Next", "re-run with --allow-launch to consent to the irreversible process"));
        }
        if (result.ExitCode is not null)
            fields.Add(("Exit code", result.ExitCode.Value.ToString(CultureInfo.InvariantCulture)));
        if (result.Error is not null)
            fields.Add(("Error", result.Error));
        if (result.Caveat is not null)
            fields.Add(("Caveat", result.Caveat));
        if (result.Recovered.Count > 0)
            fields.Add(("Recovered", string.Join("; ", result.Recovered)));
        FactsRenderer.Write(console, fields, presented.Outcome == CliOutcome.Success, context.Summary);
    }
}

internal sealed class JournalShowPresenter : CliPresenter<JournalShowOutput>
{
    public override ICliResult ToResult(JournalShowOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, JournalShowOutput result, ICliResult presented, CliRenderContext context)
    {
        var rows = result.Rows.Select(row => (IReadOnlyList<PresentedValue>)
        [
            new(row.Sequence.ToString(CultureInfo.InvariantCulture), Emphasis.Muted),
            new(row.Operation),
            new(row.Step),
            new(row.Kind, row.Kind == "Outcome" ? Emphasis.Positive : Emphasis.Neutral),
            new(row.Writes),
        ]).ToList();
        RichViewRenderer.Render(console, new PresentationView([
            new FieldsSection([PresentedField.Of("Total", result.Total.ToString(CultureInfo.InvariantCulture))])
            {
                Title = "Journal",
            },
            new TableSection(["Sequence", "Operation", "Step", "Kind", "Writes"], rows)
            {
                Title = $"Entries ({result.Rows.Count})",
            },
        ]));
    }
}

internal sealed class KernelRecoverPresenter : CliPresenter<KernelRecoverOutput>
{
    public override ICliResult ToResult(KernelRecoverOutput result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, KernelRecoverOutput result, ICliResult presented, CliRenderContext context)
    {
        var fields = new List<(string Label, string? Value)>
        {
            ("Interrupted", result.Interrupted.ToString(CultureInfo.InvariantCulture)),
            ("Retryable", result.Retryable.ToString(CultureInfo.InvariantCulture)),
        };
        if (result.Quarantined.Count > 0)
        {
            fields.Add(("Quarantined",
                string.Join("; ", result.Quarantined)
                + " — the platform will not guess about these"));
        }
        FactsRenderer.Write(console, fields, succeeded: true, context.Summary);
    }
}

internal sealed class PlatformStatusPresenter : CliPresenter<PlatformStatusOutput>
{
    private const int CatalogGroupThreshold = 3;

    public override ICliResult ToResult(PlatformStatusOutput result) =>
        CliResult.Success(new PlatformStatusPayload(
            result.Games.Games, result.Status, result.Age, result.Observed, result.Detail));

    public override void Render(
        IAnsiConsole console, PlatformStatusOutput result, ICliResult presented, CliRenderContext context)
    {
        if (result.Status == "unknown")
        {
            FactsRenderer.Write(
                console,
                [
                    ("Status", "unknown"),
                    ("Reason", result.Detail ?? "No status snapshot has been published."),
                ],
                succeeded: true,
                title: "Game library");
            return;
        }

        var sections = new List<PresentationSection>();
        if (result.Status == "stale")
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("Status", "stale", Emphasis.Warning),
                PresentedField.Of("Age", result.Age, Emphasis.Warning),
                PresentedField.Of("Observed", result.Observed, Emphasis.Muted),
            ])
            {
                Title = "Status snapshot",
            });
        }

        var views = result.Games.Games;
        if (views.Count == 0)
        {
            sections.Add(new FieldsSection([
                PresentedField.Of("Games", "no game modules installed"),
                PresentedField.Of("Next", PlatformStatusCommand.BrowseGames, Emphasis.Accent),
                PresentedField.Of("Advice", PlatformStatusCommand.PackageAdvice, Emphasis.Muted),
            ])
            {
                Title = "Game library",
            });
            RichViewRenderer.Render(console, new PresentationView(sections));
            return;
        }

        var needsSetup = new List<LauncherGameView>();
        var ready = new List<LauncherGameView>();
        var passive = new List<LauncherGameView>();
        // A storefront can report every app it knows, so a single missing app is not enough
        // evidence that a card is catalogue filler. Collapse only a group large enough to be a
        // catalogue; a dedicated module's one "not installed" card stays actionable.
        var catalogIds = views
            .Where(IsStorefrontRow)
            .GroupBy(game => PlatformStatusCommand.StoreOf(game)!, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() >= CatalogGroupThreshold)
            .SelectMany(group => group.Select(game => game.Id))
            .ToHashSet(StringComparer.Ordinal);
        var catalog = new List<LauncherGameView>();
        foreach (var view in views)
        {
            // Status is an action list for this machine, not a catalogue: keep installed/local
            // cards and collapse the rest into one count.
            if (catalogIds.Contains(view.Id))
                catalog.Add(view);
            else if (IsPassiveStoreCard(view))
                passive.Add(view);
            else
                (view.Ready ? ready : needsSetup).Add(view);
        }

        if (needsSetup.Count > 0)
            sections.Add(StatusList("Needs attention", needsSetup));
        if (ready.Count > 0)
            sections.Add(StatusList("Ready", ready));
        if (passive.Count > 0)
            sections.Add(PassiveStoreSection(passive));
        if (catalog.Count > 0)
        {
            var store = catalog
                .Select(PlatformStatusCommand.StoreOf)
                .Where(name => !string.IsNullOrWhiteSpace(name))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
            sections.Add(new FieldsSection([
                PresentedField.Of(
                    "Advice", $"Install one in {where} to add it here.", Emphasis.Muted),
            ])
            {
                Title = $"Not installed ({catalog.Count})",
            });
        }
        RichViewRenderer.Render(console, new PresentationView(sections));
    }

    private static bool IsStorefrontRow(LauncherGameView game) =>
        !game.Ready
        && game.InstallState == LauncherGameInstallState.NotInstalled
        && PlatformStatusCommand.StoreOf(game) is not null
        && game.Stats is null
        && game.Instances.Count == 0
        && string.IsNullOrWhiteSpace(game.SelectedInstanceId);

    private static bool IsPassiveStoreCard(LauncherGameView game) =>
        game.Ready
        && !game.Capabilities.HasMods
        && !game.Capabilities.ManagesInstall
        && !game.Capabilities.CanLaunch
        && PlatformStatusCommand.StoreOf(game) is not null;

    private static FieldsSection PassiveStoreSection(IReadOnlyList<LauncherGameView> games)
    {
        var store = games
            .Select(PlatformStatusCommand.StoreOf)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var where = store.Length == 1 ? StoreName(store[0]!) : "your game store";
        return new FieldsSection([
            PresentedField.Of(
                "Advice", $"Launch these from {where}; they have no launcher-managed setup.",
                Emphasis.Muted),
        ])
        {
            Title = $"{where} library ({games.Count})",
        };
    }

    private static CardsSection StatusList(string title, IReadOnlyList<LauncherGameView> games)
    {
        var cards = games.Select(game =>
        {
            var playtime = game.Stats is { TotalSeconds: > 0 } stats
                ? $" ({PlatformStatusCommand.Playtime(stats.TotalSeconds)})" : string.Empty;
            var fields = new List<PresentedField>();
            var next = game.Next is PlatformStatusCommand.Ready ? null : game.Next;
            var summary = PlatformStatusCommand.SummaryForTerminal(game);
            if (!string.IsNullOrWhiteSpace(summary) && summary != next)
                fields.Add(PresentedField.Of(string.Empty, summary));
            if (!string.IsNullOrWhiteSpace(next))
                fields.Add(PresentedField.Of("Next", next));
            var progress = !game.Ready && game.Steps.Count > 1
                ? $"  {game.Steps.Count(step => step.Done)}/{game.Steps.Count} steps complete" : "";
            return new PresentedCard(game.DisplayName + playtime + progress, null, fields)
            {
                TitleEmphasis = game.Ready ? Emphasis.Positive : Emphasis.Warning,
            };
        }).ToArray();
        return new CardsSection(cards) { Title = $"{title} ({cards.Length})" };
    }

    private static string StoreName(string value) =>
        char.ToUpperInvariant(value[0]) + value[1..];
}

internal sealed class DoctorPresenter : CliPresenter<DoctorResult>
{
    public override ICliResult ToResult(DoctorResult result)
    {
        var payload = ToPayload(result);
        if (result.Healthy)
            return CliResult.Success(payload);

        var errors = result.Diagnostics.Count(item => item.Severity == DoctorSeverity.Error);
        return CliResult.Failure(
            payload,
            new ApiError(
                "doctor.unhealthy",
                $"Doctor reported {errors} error{(errors == 1 ? string.Empty : "s")}.",
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["diagnostics"] = result.Diagnostics.Count.ToString(CultureInfo.InvariantCulture),
                }));
    }

    public override void Render(
        IAnsiConsole console, DoctorResult result, ICliResult presented, CliRenderContext context)
    {
        var verdict = new List<PresentedField>
        {
            PresentedField.Of("Health", result.Healthy ? "healthy" : "unhealthy",
                result.Healthy ? Emphasis.Positive : Emphasis.Negative),
            PresentedField.Of("Checks", result.Diagnostics.Count.ToString(CultureInfo.InvariantCulture)),
        };
        if (result.Truncated)
            verdict.Add(PresentedField.Of("Truncated", "yes", Emphasis.Warning));
        var sections = new List<PresentationSection>
        {
            new FieldsSection(verdict) { Title = "Health check" },
        };
        foreach (var group in result.Diagnostics.OrderByDescending(item => item.Severity)
                     .ThenBy(item => Area(item.Area), StringComparer.Ordinal)
                     .GroupBy(item => item.Severity))
        {
            if (group.Key == DoctorSeverity.Information)
            {
                var rows = group.Select(item => (IReadOnlyList<PresentedValue>)
                    [new(Label(item), Emphasis.Positive), new(DetailText(item))]).ToArray();
                sections.Add(new TableSection(["Check", "Detail"], rows)
                {
                    Title = $"Information ({rows.Length})",
                });
                continue;
            }

            var cards = group.Select(Finding).ToArray();
            var title = group.Key switch
            {
                DoctorSeverity.Error => "Errors",
                DoctorSeverity.Warning => "Warnings",
                _ => "Other diagnostics",
            };
            sections.Add(new CardsSection(cards) { Title = $"{title} ({cards.Length})" });
        }
        RichViewRenderer.Render(console, new PresentationView(sections));
    }

    private static LauncherDoctorView ToPayload(DoctorResult result) =>
        new(
            result.Healthy,
            result.Truncated,
            result.Diagnostics.Select(item => new LauncherDoctorDiagnosticView(
                Area(item.Area),
                item.Probe,
                item.Code,
                Severity(item.Severity),
                item.Remediation,
                Token(item.RepairDisposition.ToString()))
            {
                Message = item.Message,
                Details = item.Details,
            }).ToArray());

    private static PresentedCard Finding(DoctorDiagnostic item)
    {
        var fields = new List<PresentedField> { PresentedField.Of("Code", item.Code, Emphasis.Muted) };
        if (!string.IsNullOrWhiteSpace(item.Message))
            fields.Add(PresentedField.Of("", item.Message));
        if (item.RepairDisposition != DoctorRepairDisposition.None)
            fields.Add(PresentedField.Of("Repair", Token(item.RepairDisposition.ToString())));
        if (!string.IsNullOrWhiteSpace(item.Remediation))
            fields.Add(PresentedField.Of(item.Remediation.StartsWith("rl ", StringComparison.Ordinal)
                ? "Next" : "Remedy", item.Remediation, Emphasis.Info));
        return new PresentedCard(Label(item), null, fields)
        {
            TitleEmphasis = item.Severity == DoctorSeverity.Error ? Emphasis.Negative : Emphasis.Warning,
        };
    }

    private static string DetailText(DoctorDiagnostic diagnostic) =>
        diagnostic.Code
        + (string.IsNullOrWhiteSpace(diagnostic.Message)
            ? string.Empty
            : $"\n{diagnostic.Message}")
        + (diagnostic.Remediation is null
            ? string.Empty
            : $"\nRemedy: {diagnostic.Remediation}")
        + (diagnostic.RepairDisposition == DoctorRepairDisposition.None
            ? string.Empty
            : $"\nRepair: {Token(diagnostic.RepairDisposition.ToString())}");

    // area / probe, collapsed to one when the probe is the area's only one and names it — the common
    // case. The pair is kept where a probe id refines its area, so the label stays informative there.
    private static string Label(DoctorDiagnostic diagnostic)
    {
        var area = Area(diagnostic.Area);
        return string.Equals(area, diagnostic.Probe, StringComparison.Ordinal)
            ? area
            : $"{area} / {diagnostic.Probe}";
    }

    private static string Area(DoctorArea value) => Token(value.ToString());

    private static string Severity(DoctorSeverity value) => value switch
    {
        DoctorSeverity.Information => "information",
        DoctorSeverity.Warning => "warning",
        DoctorSeverity.Error => "error",
        _ => "unknown",
    };

    private static string Token(string value) => string.Concat(value.Select((character, index) =>
        index > 0 && char.IsUpper(character)
            ? $"-{char.ToLowerInvariant(character)}"
            : char.ToLowerInvariant(character).ToString()));
}

internal sealed class CommandCatalogPresenter : CliPresenter<LauncherCommandCatalog>
{
    public override ICliResult ToResult(LauncherCommandCatalog result) => CliResult.Success(result);

    public override void Render(
        IAnsiConsole console, LauncherCommandCatalog result, ICliResult presented, CliRenderContext context) =>
        CommandManual.Catalog(console, result, context.ApplicationName);
}
