using System.Globalization;
using Re.Abi;
using Re.Cli;
using Re.Contracts.Commands;
using Re.GameKit;
using Re.Host;
using Re.Module.Sdk;
using Re.Modules;
using Re.Platform.Local;
using Re.Platform.Local.Jobs;
using Re.Platform.Local.Secrets;
using Re.Product;
using Re.Vocab.Core;
using Respect.CommandLine;

namespace Re.Cli.App;

/// <summary>Recognizes and serves the passive <c>library list</c> and <c>library show</c>
/// queries from the host-owned library read-model snapshot. It never opens product.db, composes
/// modules, starts jobs, invokes providers or starts an implicit refresh; write commands and
/// <c>--refresh</c> stay on the active composition path.</summary>
internal static class PassiveLibraryRead
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.Ordinal)
    {
        "--query",
        "--category",
        "--tag",
        "--genre",
        "--platform",
        "--runner",
        "--runner-kind",
        "--sort",
        "--limit",
        "--profile",
        "--root",
        "--output",
        "--frontend",
        "--cache",
    };

    internal static bool Matches(IReadOnlyList<string> remaining) =>
        MatchesLibraryList(remaining) || MatchesLibraryShow(remaining);

    internal static bool MatchesLibraryList(IReadOnlyList<string> remaining)
    {
        if (HasEarlyHelpOrVersion(remaining) || HasRefresh(remaining))
            return false;
        var positional = Positionals(remaining);
        return positional.Count == 2
            && positional[0] == "library"
            && positional[1] == "list";
    }

    internal static bool MatchesLibraryShow(IReadOnlyList<string> remaining)
    {
        if (HasEarlyHelpOrVersion(remaining) || HasRefresh(remaining))
            return false;
        var positional = Positionals(remaining);
        return positional.Count == 3
            && positional[0] == "library"
            && positional[1] == "show";
    }

    internal static async Task<int> RunAsync(
        string[] args,
        ProductPaths paths,
        string version,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var store = LibraryReadModelStore.ForDataRoot(paths.Data);
        LibraryReadModelSnapshot? snapshot = null;
        string? readError = null;
        if (store.TryRead(out var loaded, out var error))
            snapshot = loaded;
        else
            readError = error;

        var source = PassiveLibraryReadSource.Create(
            snapshot, readError, paths, now ?? DateTimeOffset.UtcNow);
        var host = new PluginHost(
            new PassiveLibraryEmptyStore(),
            new AppEvents(),
            new LocalJobs(),
            new SecretServiceVault());
        host.AddPlugin(
            PassiveLibraryReadModelPlugin.Id,
            new PassiveLibraryReadModelPlugin(source),
            TrustLevel.Signed);
        await host.BuildAsync().ConfigureAwait(false);
        var app = ReCliApplication.Create(host, new ApplicationOptions
        {
            Name = "rl",
            Version = version,
            Parser = CliArguments.ApplicationParser,
        });
        return await app.RunAsync(args).ConfigureAwait(false);
    }

    private static bool HasRefresh(IReadOnlyList<string> remaining) =>
        remaining.Any(value => value == "--refresh"
            || value.StartsWith("--refresh=", StringComparison.Ordinal));

    private static bool HasEarlyHelpOrVersion(IReadOnlyList<string> remaining) =>
        remaining.Any(value => value is "--help" or "-h" or "--version");

    private static List<string> Positionals(IReadOnlyList<string> remaining)
    {
        var positional = new List<string>(3);
        var skipValue = false;
        foreach (var value in remaining)
        {
            if (skipValue)
            {
                skipValue = false;
                if (string.Equals(value, "--", StringComparison.Ordinal))
                    break;
                continue;
            }
            if (string.Equals(value, "--", StringComparison.Ordinal))
                break;
            if (value.Length == 0 || value[0] == '-')
            {
                if (ValueOptions.Contains(value))
                    skipValue = true;
                continue;
            }
            positional.Add(value);
        }
        return positional;
    }

    /// <summary>An empty store for the passive library host: any accidental durable access is a
    /// miss and cannot create product.db or any other state.</summary>
    private sealed class PassiveLibraryEmptyStore : IStore
    {
        public Task<T?> GetAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => Task.FromResult<T?>(null);

        public Task SetAsync<T>(EntityRef entity, T value, CancellationToken ct = default)
            where T : class => Task.CompletedTask;

        public Task<bool> DeleteAsync<T>(EntityRef entity, CancellationToken ct = default)
            where T : class => Task.FromResult(false);

        public async IAsyncEnumerable<(EntityRef Entity, T Value)> QueryAsync<T>(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
            where T : class
        {
            await Task.CompletedTask.ConfigureAwait(false);
            yield break;
        }
    }
}

internal enum PassiveLibrarySnapshotKind
{
    Unknown,
    Fresh,
    Stale,
}

internal sealed record PassiveLibraryReadState(
    PassiveLibrarySnapshotKind Kind,
    LibraryReadModelSnapshot? Snapshot,
    string? Reason,
    DateTimeOffset Now);

internal sealed record PassiveLibraryReadSource(PassiveLibraryReadState State)
{
    internal static PassiveLibraryReadSource Create(
        LibraryReadModelSnapshot? snapshot,
        string? readError,
        ProductPaths paths,
        DateTimeOffset now)
    {
        var reference = now.ToUniversalTime();
        if (snapshot is null)
        {
            var reason = string.IsNullOrWhiteSpace(readError)
                ? "No library snapshot has been published."
                : readError!;
            return new(new PassiveLibraryReadState(
                PassiveLibrarySnapshotKind.Unknown, null, reason, reference));
        }

        var scope = LibraryReadModelStore.ScopeFor(paths.ProfileRoot, paths.PortableRoot);
        if (!string.Equals(snapshot.Scope, scope, StringComparison.Ordinal))
        {
            return new(new PassiveLibraryReadState(
                PassiveLibrarySnapshotKind.Unknown,
                null,
                $"Library snapshot scope '{snapshot.Scope}' does not match this profile.",
                reference));
        }

        var kind = LibraryReadModelStore.IsStale(snapshot, reference)
            ? PassiveLibrarySnapshotKind.Stale
            : PassiveLibrarySnapshotKind.Fresh;
        return new(new PassiveLibraryReadState(kind, snapshot, null, reference));
    }
}

/// <summary>Mounts the passive library surface over one snapshot source. It composes no module,
/// opens no product store and registers no live provider.</summary>
internal sealed class PassiveLibraryReadModelPlugin : IPlugin
{
    internal static readonly PluginId Id = new("re.cli.passive-library-read-model");

    private readonly PassiveLibraryReadSource _source;

    internal PassiveLibraryReadModelPlugin(PassiveLibraryReadSource source) =>
        _source = source ?? throw new ArgumentNullException(nameof(source));

    public void Configure(IPluginBuilder builder)
    {
        builder.Export(_ => _source);
        builder.AddCommand<PassiveLibraryListCommand, LibraryListInput, ProductCommandResult>();
        builder.AddCommand<PassiveLibraryShowCommand, LibraryShowInput, ProductCommandResult>();
    }

    public Task ActivateAsync(IActivationContext context, CancellationToken ct) =>
        Task.CompletedTask;

    public Task DeactivateAsync(CancellationToken ct) => Task.CompletedTask;
}

/// <summary>Input for the unified listing. The shape matches the active command so every filter,
/// sort and limit switch binds identically on the passive path.</summary>
internal sealed record LibraryListInput(
    [property: Option("--query", help: "Case-insensitive text over id, name and summary.")]
    string? Query = null,
    [property: Option("--category", help: "Only entries in this category.")]
    string? Category = null,
    [property: Option("--tag", help: "Only entries with this tag.")] string? Tag = null,
    [property: Option("--genre", help: "Only entries with this genre.")] string? Genre = null,
    [property: Option("--platform", help: "Only this platform.")] string? Platform = null,
    [property: Option("--runner", help: "Only entries whose default profile uses this runner.")]
    string? Runner = null,
    [property: Option("--runner-kind", help: "Only entries whose default profile uses this kind.")]
    string? RunnerKind = null,
    [property: Flag("--favorite", help: "Only favorites.")] bool Favorite = false,
    [property: Flag("--hidden", help: "Only hidden entries.")] bool Hidden = false,
    [property: Flag("--include-hidden", help: "Include hidden entries in the result.")]
    bool IncludeHidden = false,
    [property: Option("--sort", help: "name, added, last-played, playtime or year; default name.")]
    string? Sort = null,
    [property: Flag("--descending", help: "Reverse the selected sort.")] bool Descending = false,
    [property: Flag("--refresh", help: "Bypass the short catalog cache.")] bool Refresh = false,
    [property: Option("--limit", help: "Maximum rows to return.")] int? Limit = null);

/// <summary>Input for one unified library entry.</summary>
internal sealed record LibraryShowInput(
    [property: Argument("id", help: "Full game id or a local recipe's short id.")]
    string Id);

internal sealed record LibraryEntryList(
    IReadOnlyList<LibraryReadModelEntryView> Games,
    int Total);

internal sealed record LibraryEntryDetail(LibraryReadModelEntryView? Entry);

[PayloadName("LibraryEntryList")]
[Command("re.product/library.list", Summary = "List the game library",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Lists every platform game contribution and every local recipe from the last host-"
        + "published library snapshot. Hidden entries are excluded unless --include-hidden is "
        + "passed. Filters are case-insensitive.",
    Examples = new[]
    {
        "rl library list",
        "rl library list --query demo --favorite --sort last-played",
        "rl library list --include-hidden --json",
    })]
internal sealed class PassiveLibraryListCommand(PassiveLibraryReadSource source)
    : ICommand<LibraryListInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        LibraryListInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(Handle(input));

    private ProductCommandResult Handle(LibraryListInput input)
    {
        var state = source.State;
        if (input.Limit is <= 0)
        {
            return ProductCommandResult.Refusal(
                "library.invalid", "--limit must be greater than zero.");
        }
        if (input.Sort is { Length: > 0 } sort
            && sort.Trim().ToLowerInvariant() is not ("name" or "added" or "last-played"
                or "playtime" or "year"))
        {
            return ProductCommandResult.Refusal(
                "library.invalid",
                "Unknown --sort. Use name, added, last-played, playtime or year.");
        }

        if (state.Kind == PassiveLibrarySnapshotKind.Unknown)
            return PassiveLibraryPresentation.UnknownList(state);

        var snapshot = state.Snapshot!;
        var available = snapshot.Entries
            .Select(entry => state.Kind == PassiveLibrarySnapshotKind.Stale
                ? entry with { Stale = true }
                : entry)
            .ToArray();
        var filtered = available.Where(entry => Matches(entry, input)).ToArray();
        var sorted = PassiveLibraryPresentation.SortEntries(filtered, input.Sort, input.Descending);
        var limited = input.Limit is { } limit
            ? sorted.Take(limit).ToArray()
            : sorted;
        var fields = PassiveLibraryPresentation.EntryListFields(limited, filtered.Length);
        var view = PassiveLibraryPresentation.EntryListView(
            limited, filtered.Length, available.Length);
        var payload = new LibraryEntryList(limited, filtered.Length);
        if (state.Kind == PassiveLibrarySnapshotKind.Stale)
        {
            return PassiveLibraryPresentation.StaleList(
                state, fields, view, payload);
        }
        return new RichProductResult(true, fields, view, payload);
    }

    private static bool Matches(LibraryReadModelEntryView entry, LibraryListInput input)
    {
        if (!string.IsNullOrWhiteSpace(input.Query))
        {
            var query = input.Query.Trim();
            if (!Contains(entry.Id, query)
                && !Contains(entry.Name, query)
                && !Contains(entry.Summary, query)
                && !Contains(entry.Notes, query))
            {
                return false;
            }
        }

        if (!MatchesList(entry.Categories, input.Category)
            || !MatchesList(entry.Tags, input.Tag)
            || !MatchesList(entry.Genres, input.Genre)
            || !MatchesValue(entry.Platform, input.Platform)
            || !MatchesValue(entry.Runner, input.Runner)
            || !MatchesValue(entry.RunnerKind, input.RunnerKind))
        {
            return false;
        }

        if (input.Favorite && !entry.Favorite)
            return false;
        if (input.Hidden && !entry.Hidden)
            return false;
        return input.IncludeHidden || input.Hidden || !entry.Hidden;
    }

    private static bool Contains(string? value, string query) =>
        value is not null && value.Contains(query, StringComparison.OrdinalIgnoreCase);

    private static bool MatchesList(IReadOnlyList<string> values, string? query) =>
        string.IsNullOrWhiteSpace(query)
        || values.Any(value => value.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase));

    private static bool MatchesValue(string? value, string? query) =>
        string.IsNullOrWhiteSpace(query)
        || (value is not null
            && value.Equals(query.Trim(), StringComparison.OrdinalIgnoreCase));
}

[PayloadName("LibraryEntryDetail")]
[Command("re.product/library.show", Summary = "Show a library entry",
    Execution = CommandExecution.ReadOnly,
    Description =
        "Reads one entry from the last host-published library snapshot by its stable id, local "
        + "recipe short id or alias. The row carries readiness, targets, capabilities and the "
        + "recorded overlay; stale snapshots are marked stale.",
    Examples = new[]
    {
        "rl library show demo",
        "rl library show library:demo",
        "rl library show demo --json",
    })]
internal sealed class PassiveLibraryShowCommand(PassiveLibraryReadSource source)
    : ICommand<LibraryShowInput, ProductCommandResult>
{
    public Task<ProductCommandResult> HandleAsync(
        LibraryShowInput input, IExecutionContext context, CancellationToken ct) =>
        Task.FromResult(Handle(input));

    private ProductCommandResult Handle(LibraryShowInput input)
    {
        var state = source.State;
        if (state.Kind == PassiveLibrarySnapshotKind.Unknown)
            return PassiveLibraryPresentation.UnknownShow(state);

        var snapshot = state.Snapshot!;
        var entries = snapshot.Entries
            .Select(entry => state.Kind == PassiveLibrarySnapshotKind.Stale
                ? entry with { Stale = true }
                : entry)
            .ToArray();
        var id = input.Id.Trim();
        var direct = entries.FirstOrDefault(entry =>
                         entry.Id.Equals(id, StringComparison.Ordinal)
                         || entry.GameId.Equals(id, StringComparison.Ordinal))
                     ?? entries.FirstOrDefault(entry =>
                         entry.GameId.Equals("library:" + id, StringComparison.Ordinal));
        var entry = direct;
        if (entry is null && snapshot.Aliases is { } aliases)
        {
            var canonical = aliases.TryGetValue(id, out var found)
                ? found
                : aliases.TryGetValue("library:" + id, out var prefixed)
                    ? prefixed
                    : null;
            if (canonical is not null)
            {
                entry = entries.FirstOrDefault(value =>
                    value.GameId.Equals(canonical, StringComparison.Ordinal));
            }
        }
        if (entry is null)
        {
            return ProductCommandResult.Refusal(
                "library.not-found",
                $"No library entry matches '{input.Id}'.");
        }

        var fields = PassiveLibraryPresentation.EntryFields(entry);
        var view = PassiveLibraryPresentation.EntryView(entry);
        var payload = new LibraryEntryDetail(entry);
        if (state.Kind == PassiveLibrarySnapshotKind.Stale)
            return PassiveLibraryPresentation.StaleShow(state, fields, view, payload);
        return new FetchProductResult(true, fields, view, payload);
    }
}

internal static class PassiveLibraryPresentation
{
    internal static IReadOnlyList<LibraryReadModelEntryView> SortEntries(
        IReadOnlyList<LibraryReadModelEntryView> entries,
        string? sort,
        bool descending)
    {
        var ordered = (sort?.Trim().ToLowerInvariant()) switch
        {
            "added" => entries.OrderBy(entry => entry.AddedAt ?? DateTimeOffset.MinValue),
            "last-played" => entries.OrderBy(
                entry => entry.LastLaunchedAt ?? DateTimeOffset.MinValue),
            "playtime" => entries.OrderBy(entry => entry.PlaytimeSeconds),
            "year" => entries.OrderBy(entry => entry.Year ?? int.MinValue),
            _ => entries.OrderBy(entry => entry.SortName ?? entry.Name,
                StringComparer.OrdinalIgnoreCase),
        };
        return descending ? ordered.Reverse().ToArray() : ordered.ToArray();
    }

    internal static IReadOnlyList<ResultField> EntryListFields(
        IReadOnlyList<LibraryReadModelEntryView> entries,
        int total)
    {
        var ready = entries.Count(entry => entry.Ready);
        var fields = new List<ResultField>
        {
            new("Games", entries.Count.ToString(CultureInfo.InvariantCulture)),
            new("Total", total.ToString(CultureInfo.InvariantCulture)),
            new("Ready", ready.ToString(CultureInfo.InvariantCulture)),
        };
        if (entries.Count == 0)
            fields.Add(new ResultField("Library", "No library entries match this list."));
        return fields;
    }

    internal static PresentationView EntryListView(
        IReadOnlyList<LibraryReadModelEntryView> entries,
        int matches,
        int available)
    {
        if (entries.Count == 0)
        {
            return PresentationView.Detail("Library", [
                PresentedField.Of("", available == 0
                    ? "No games in the library yet."
                    : "No games match these filters."),
                PresentedField.Of("Next", available == 0
                    ? "rl library --help"
                    : "rl library list --include-hidden"),
            ]);
        }

        var rows = entries.Select(entry =>
        {
            var year = entry.Year is { } value ? $" ({value})" : "";
            var flags = EntryFlags(entry);
            var name = (flags.Length == 0 ? "" : flags + " ") + entry.Name + year;
            var source = string.IsNullOrEmpty(entry.RunnerKind) || entry.RunnerKind == entry.Source
                ? entry.Source
                : $"{entry.Source} · {entry.RunnerKind}";
            return (IReadOnlyList<PresentedValue>)[
                new(name,
                    entry.Favorite ? Emphasis.Accent : Emphasis.Neutral),
                new(entry.Id, Emphasis.Info),
                new(source, Emphasis.Muted),
                new(Re.GameKit.DisplayText.PlaytimeOrNever(entry.PlaytimeSeconds)),
                new(entry.Stale ? "stale" : entry.Ready ? "ready" : "setup",
                    entry.Ready && !entry.Stale ? Emphasis.Positive : Emphasis.Warning),
            ];
        }).ToArray();
        var count = entries.Count == matches ? $"{matches}" : $"{entries.Count} of {matches}";
        var ready = entries.Count(entry => entry.Ready && !entry.Stale);
        var sections = new List<PresentationSection>
        {
            new TableSection(["Game", "ID", "Source", "Playtime", "State"], rows)
            {
                Title = $"Library ({count}) · {ready} ready",
            },
        };
        var actions = entries.Where(entry => !entry.Ready || entry.Stale).Select(entry =>
        {
            var fields = new List<PresentedField>();
            if (!string.IsNullOrWhiteSpace(entry.Summary))
                fields.Add(PresentedField.Of("", entry.Summary));
            var next = entry.Stale ? "rl library list --refresh" : entry.Next;
            if (!string.IsNullOrWhiteSpace(next) && next != entry.Summary)
                fields.Add(PresentedField.Of("Next", next));
            return new PresentedCard(entry.Name, null, fields) { TitleEmphasis = Emphasis.Warning };
        }).Where(card => card.Fields.Count > 0).ToArray();
        if (actions.Length > 0)
            sections.Add(new CardsSection(actions) { Title = "Needs attention" });
        return new PresentationView(sections);
    }

    internal static IReadOnlyList<ResultField> EntryFields(LibraryReadModelEntryView entry)
    {
        var fields = new List<ResultField>
        {
            new("Id", entry.Id),
            new("Game id", entry.GameId),
            new("Name", entry.Name),
            new("Source", entry.Source),
            new("Kind", entry.Kind),
            new("Ready", entry.Ready ? "yes" : "no"),
            new("Summary", entry.Summary),
            new("Install", entry.InstallDetail ?? entry.InstallState),
            new("Targets", entry.Targets.Count.ToString(CultureInfo.InvariantCulture)),
            new("Favorite", entry.Favorite ? "yes" : "no"),
            new("Hidden", entry.Hidden ? "yes" : "no"),
        };
        if (entry.Next is { Length: > 0 } next)
            fields.Add(new ResultField("Next", next));
        return fields;
    }

    internal static FetchView EntryView(LibraryReadModelEntryView entry)
    {
        var sections = new List<FetchSection>
        {
            new(
                "Entry",
                [
                    ProductPresentation.Fact(FetchIcon.Info, "Source", entry.Source),
                    ProductPresentation.Fact(
                        FetchIcon.State, "Install",
                        entry.InstallDetail ?? entry.InstallState,
                        entry.Ready ? Emphasis.Positive : Emphasis.Warning),
                    ProductPresentation.Fact(
                        FetchIcon.Info, "Targets",
                        entry.Targets.Count.ToString(CultureInfo.InvariantCulture)),
                    ProductPresentation.Fact(
                        FetchIcon.Info, "Capabilities",
                        Join(entry.Capabilities)),
                ]),
        };
        if (entry.Targets.Count > 0)
        {
            sections.Add(new FetchSection(
                "Targets",
                entry.Targets.Select(target => ProductPresentation.Fact(
                    target.Active ? FetchIcon.State : FetchIcon.Info,
                    target.Name,
                    target.Detail ?? target.Kind,
                    target.Active ? Emphasis.Positive : Emphasis.Muted)).ToArray()));
        }
        if (entry.Steps.Count > 0)
        {
            sections.Add(new FetchSection(
                "Readiness",
                entry.Steps.Select(step => ProductPresentation.Fact(
                    step.Done ? FetchIcon.State : FetchIcon.Info,
                    step.Label,
                    step.Done ? "done" : step.Command ?? "pending",
                    step.Done ? Emphasis.Positive : Emphasis.Warning)).ToArray()));
        }
        if (entry.Notes is { Length: > 0 } notes)
        {
            sections.Add(new FetchSection(
                "Notes",
                [ProductPresentation.Fact(FetchIcon.Info, "Notes", notes, Emphasis.Muted)]));
        }

        return ProductPresentation.Fetch(
            $"{entry.Name} @ {entry.Source}",
            new FetchEmblem(entry.Name, entry.GameId),
            sections,
            entry.Next,
            ImageArt.FromFile(entry.ArtworkPath));
    }

    internal static ProductCommandResult UnknownList(PassiveLibraryReadState state)
    {
        var reason = state.Reason ?? "No library snapshot has been published.";
        var fields = new List<ResultField>
        {
            new("Status", "unknown"),
            new("Reason", reason),
            new("Age", "unknown"),
            new("Next", "rl library list --refresh"),
        };
        var view = PresentationView.Detail("Library snapshot", [
            PresentedField.Of("Status", "unknown", Emphasis.Warning),
            PresentedField.Of("Reason", reason, Emphasis.Muted),
            PresentedField.Of("Age", "unknown", Emphasis.Muted),
            PresentedField.Of("Next", "rl library list --refresh", Emphasis.Accent),
        ]);
        return new RichProductResult(true, fields, view, new LibraryEntryList([], 0));
    }

    internal static ProductCommandResult UnknownShow(PassiveLibraryReadState state)
    {
        var reason = state.Reason ?? "No library snapshot has been published.";
        var fields = new List<ResultField>
        {
            new("Status", "unknown"),
            new("Reason", reason),
            new("Age", "unknown"),
            new("Next", "rl library list --refresh"),
        };
        var view = PresentationView.Detail("Library snapshot", [
            PresentedField.Of("Status", "unknown", Emphasis.Warning),
            PresentedField.Of("Reason", reason, Emphasis.Muted),
            PresentedField.Of("Age", "unknown", Emphasis.Muted),
            PresentedField.Of("Next", "rl library list --refresh", Emphasis.Accent),
        ]);
        return new RichProductResult(true, fields, view, new LibraryEntryDetail(null));
    }

    internal static ProductCommandResult StaleList(
        PassiveLibraryReadState state,
        IReadOnlyList<ResultField> baseFields,
        PresentationView baseView,
        object payload)
    {
        var snapshot = state.Snapshot!;
        var age = LibraryReadModelStore.FormatAge(LibraryReadModelStore.Age(snapshot, state.Now));
        var observed = snapshot.ObservedAt.ToLocalTime().ToString("u", CultureInfo.InvariantCulture);
        var fields = new List<ResultField>(baseFields.Count + 3)
        {
            new("Status", "stale"),
            new("Age", age),
            new("Observed", observed),
        };
        fields.AddRange(baseFields);
        var statusSection = new FieldsSection([
            PresentedField.Of("Status", "stale", Emphasis.Warning),
            PresentedField.Of("Age", age, Emphasis.Warning),
            PresentedField.Of("Observed", observed, Emphasis.Muted),
        ])
        { Title = "Library snapshot" };
        var sections = new List<PresentationSection>(baseView.Sections.Count + 1)
        {
            statusSection,
        };
        sections.AddRange(baseView.Sections);
        return new RichProductResult(true, fields, new PresentationView(sections), payload);
    }

    internal static ProductCommandResult StaleShow(
        PassiveLibraryReadState state,
        IReadOnlyList<ResultField> baseFields,
        FetchView baseView,
        object payload)
    {
        var snapshot = state.Snapshot!;
        var age = LibraryReadModelStore.FormatAge(LibraryReadModelStore.Age(snapshot, state.Now));
        var observed = snapshot.ObservedAt.ToLocalTime().ToString("u", CultureInfo.InvariantCulture);
        var fields = new List<ResultField>(baseFields.Count + 3)
        {
            new("Status", "stale"),
            new("Age", age),
            new("Observed", observed),
        };
        fields.AddRange(baseFields);
        var statusSection = new FetchSection(
            "Library snapshot",
            [
                ProductPresentation.Fact(FetchIcon.Clock, "Status", "stale", Emphasis.Warning),
                ProductPresentation.Fact(FetchIcon.Clock, "Age", age, Emphasis.Warning),
                ProductPresentation.Fact(FetchIcon.Clock, "Observed", observed, Emphasis.Muted),
            ]);
        var sections = new List<FetchSection>(baseView.Sections.Count + 1) { statusSection };
        sections.AddRange(baseView.Sections);
        var view = new FetchView(baseView.Heading, sections)
        {
            Next = baseView.Next,
            Emblem = baseView.Emblem,
            Art = baseView.Art,
        };
        return new FetchProductResult(true, fields, view, payload);
    }

    private static string EntryFlags(LibraryReadModelEntryView entry)
    {
        if (!entry.Favorite && !entry.Hidden)
            return string.Empty;
        return string.Join(" ", new[]
        {
            entry.Favorite ? "★" : null,
            entry.Hidden ? "hidden" : null,
        }.Where(value => value is not null));
    }

    private static string Join(IReadOnlyList<string> values) =>
        values.Count == 0 ? "none" : string.Join(", ", values);
}
