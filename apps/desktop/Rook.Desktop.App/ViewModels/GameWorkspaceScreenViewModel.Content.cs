using System.Collections.ObjectModel;
using System.Globalization;
using Re.Product;

namespace Rook.Desktop.App.ViewModels;

/// <summary>One content entry row with projected display metadata and edit affordances.</summary>
public sealed record WorkspaceContentEntryViewModel(
    string Id,
    string Name,
    string Kind,
    string Version,
    bool Enabled,
    int OrderIndex,
    string Source,
    string Issue,
    bool HasIssue,
    bool CanToggle,
    bool CanMoveUp,
    bool CanMoveDown,
    bool Pinned,
    string Detail,
    string ToggleLabel,
    ContentBadge? Badge,
    string Requires,
    string RequiredBy,
    string GameId,
    string InstanceId)
{
    public ContentPresentation Presentation { get; init; } = new("", null, null, null);
    public bool HasOrder => OrderIndex >= 0;
    public string OrderText => HasOrder ? (OrderIndex + 1).ToString(CultureInfo.InvariantCulture) : string.Empty;
    public bool CanMove => CanMoveUp || CanMoveDown;
    public string StateLabel => Enabled ? "Enabled" : "Disabled";
}

public sealed partial class WorkspaceContentProfileViewModel
{
    /// <summary>Projects one profile's entries in active load order when the profile reports
    /// order editing, followed by remaining entries in profile order, and formats per-entry
    /// conflict text, detail and move affordances.</summary>
    private static IReadOnlyList<WorkspaceContentEntryViewModel> ProjectEntries(ContentProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        IReadOnlyList<ContentEntry> entries = profile.Entries;

        var edit = profile.Edit;
        var supportsEnabled = edit?.Enabled == true;
        var supportsOrder = edit?.Order == true;
        var activeOrderCount = 0;
        if (supportsOrder)
        {
            activeOrderCount = entries.Count(entry => entry.Enabled && entry.Order is not null);
            // LINQ ordering is stable: keep provider order for ties and inactive entries.
            entries = entries.OrderBy(entry => !entry.Enabled || entry.Order is null)
                .ThenBy(entry => entry.Enabled ? entry.Order ?? 0 : 0)
                .ToArray();
        }

        var conflicts = profile.Conflicts?.ToLookup(conflict => conflict.PackageId, FormatConflict, StringComparer.Ordinal);
        // Resolve both directions once. Unknown external ids are still useful in the inspector.
        var names = new Dictionary<string, string>(entries.Count, StringComparer.Ordinal);
        var consumers = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            names.TryAdd(entry.Id, entry.Name);
            foreach (var dependency in entry.Dependencies)
            {
                if (!consumers.TryGetValue(dependency, out var list))
                    consumers[dependency] = list = [];
                list.Add(entry.Name);
            }
        }

        var projected = new WorkspaceContentEntryViewModel[entries.Count];
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            var inActiveOrder = supportsOrder && index < activeOrderCount;
            var issue = conflicts is null ? string.Empty : string.Join("; ", conflicts[entry.Id]);
            var version = entry.Version ?? string.Empty;
            var source = entry.Source ?? string.Empty;
            projected[index] = new WorkspaceContentEntryViewModel(
                entry.Id,
                entry.Name,
                entry.Kind,
                version,
                entry.Enabled,
                inActiveOrder ? index : -1,
                source,
                issue,
                issue.Length > 0,
                supportsEnabled && !string.Equals(entry.Facts.GetValueOrDefault("editable"), "false", StringComparison.OrdinalIgnoreCase),
                inActiveOrder && index > 0,
                inActiveOrder && index < activeOrderCount - 1,
                entry.Pinned,
                FormatDetail(version, entry.Kind, source),
                entry.Enabled ? "Disable" : "Enable",
                entry.Badge,
                entry.Dependencies.Count == 0 ? "" : string.Join(", ", entry.Dependencies.Select(id => names.GetValueOrDefault(id, id))),
                consumers.TryGetValue(entry.Id, out var users) ? string.Join(", ", users) : "",
                profile.GameId,
                profile.InstanceId)
            {
                Presentation = ContentPresentation.From(entry.Facts,
                    entry.Name.Contains(version, StringComparison.OrdinalIgnoreCase) ? null : version,
                    profile.Categories.FirstOrDefault(c => c.Kind == entry.Kind)?.Catalogs.FirstOrDefault(c => c.Id == source)?.Title ?? source,
                    entry.Badge?.Description),
            };
        }
        return projected;
    }

    private static string FormatDetail(string version, string kind, string source)
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(version))
            parts.Add(version.Trim());
        if (!string.IsNullOrWhiteSpace(kind))
            parts.Add(kind.Trim());
        if (!string.IsNullOrWhiteSpace(source))
            parts.Add(source.Trim());
        return string.Join(" · ", parts);
    }

    internal static string FormatConflict(ContentConflict conflict)
    {
        var kind = conflict.Kind?.Trim() ?? string.Empty;
        var message = conflict.Message?.Trim() ?? string.Empty;
        if (kind.Length == 0)
            return message.Length == 0 ? "conflict" : message;
        return message.Length == 0 ? kind : $"{kind}: {message}";
    }
}

public sealed partial class GameWorkspaceScreenViewModel
{
    private static readonly IReadOnlyList<WorkspaceContentEntryViewModel> NoEntries = [];
    private static readonly IReadOnlyList<string> NoIssues = [];
    private string _contentSearch = string.Empty;
    private bool? _enabledFilter;
    private bool _pinnedOnly;
    private string? _badgeFilter;
    private bool _issuesOnly;
    private IReadOnlyList<WorkspaceContentEntryViewModel> _visibleEntries = NoEntries;
    private string _contentCountLabel = string.Empty;
    private (string Root, bool Dependents, string Label)? _trace;
    private ContentProfile? _tracedProfile;
    private HashSet<string>? _tracedIds;
    public string? TraceLabel => _trace?.Label;
    public bool HasFilters => !string.IsNullOrWhiteSpace(_contentSearch) || _enabledFilter.HasValue
        || _issuesOnly || _pinnedOnly || _badgeFilter is not null || _trace.HasValue;
    public string ContentEmptyLabel => HasFilters
        ? "No matching content" : $"No {CategoryTitle.ToLowerInvariant()} installed";
    private IReadOnlyList<string> _contentIssues = NoIssues;
    private bool _canSort;
    private string? _contentGameId;
    private string? _contentInstanceId;
    private bool _hasContentIdentity;

    /// <summary>Case-insensitive search over visible entry names, ids, kinds, versions and
    /// sources. Whitespace is ignored; changing it re-filters the selected profile.</summary>
    public string ContentSearch
    {
        get => _contentSearch;
        set
        {
            var next = value ?? string.Empty;
            if (SetProperty(ref _contentSearch, next))
                RefreshContent();
        }
    }

    /// <summary>Whether only enabled entries are visible.</summary>
    public bool EnabledOnly
    {
        get => _enabledFilter == true;
        set => FilterState(value ? true : null);
    }

    public bool DisabledOnly
    {
        get => _enabledFilter == false;
        set => FilterState(value ? false : null);
    }

    private void FilterState(bool? enabled)
    {
        if (_enabledFilter == enabled) return;
        _enabledFilter = enabled;
        OnPropertyChanged(nameof(EnabledOnly));
        OnPropertyChanged(nameof(DisabledOnly));
        RefreshContent();
    }

    public bool PinnedOnly
    {
        get => _pinnedOnly;
        set { if (SetProperty(ref _pinnedOnly, value)) RefreshContent(); }
    }

    public string? BadgeFilter
    {
        get => _badgeFilter;
        set { if (SetProperty(ref _badgeFilter, value)) RefreshContent(); }
    }


    internal void ClearFilters()
    {
        ResetContentFilters();
        RefreshContent();
    }

    internal void Trace(WorkspaceContentEntryViewModel root, bool dependents)
    {
        if (!_visibleEntries.Contains(root)) return;
        ResetContentFilters();
        _trace = (root.Id, dependents, dependents ? $"Depends on {root.Name}" : $"Required by {root.Name}");
        RefreshContent();
    }

    internal void ClearTrace()
    {
        ResetTrace();
        RefreshContent();
    }

    private void ResetTrace()
    {
        _trace = null;
        _tracedProfile = null;
        _tracedIds = null;
    }

    // Include the root so selecting all also selects the initiating change.
    // Walk exact ids, not captions, and stop at missing entries and cycles.
    private void ResolveTrace(ContentProfile profile)
    {
        if (_trace is not { } trace || ReferenceEquals(profile, _tracedProfile)) return;
        if (!profile.Entries.Any(e => e.Id == trace.Root))
        {
            ResetTrace();
            return;
        }
        var links = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var entry in profile.Entries)
        foreach (var dependency in entry.Dependencies)
        {
            var from = trace.Dependents ? dependency : entry.Id;
            if (!links.TryGetValue(from, out var adjacent))
                links[from] = adjacent = [];
            adjacent.Add(trace.Dependents ? entry.Id : dependency);
        }
        var seen = new HashSet<string>(StringComparer.Ordinal) { trace.Root };
        var pending = new Stack<string>();
        pending.Push(trace.Root);
        while (pending.TryPop(out var id))
        {
            if (!links.TryGetValue(id, out var adjacent)) continue;
            foreach (var next in adjacent)
                if (seen.Add(next)) pending.Push(next);
        }
        _tracedProfile = profile;
        _tracedIds = seen;
    }

    public string? OrderDescription => SelectedProfile?.Profile.OrderDescription;
    public bool HasOrderDescription => !EmptyCategory && !string.IsNullOrWhiteSpace(OrderDescription);
    public bool ShowManagement => !EmptyCategory || RequiresDeployment || HasIssues || ContentProfilesHasMore;
    public bool ShowAddContent => CanBrowse && !EmptyCategory;
    public bool RequiresDeployment => SelectedProfile?.Profile is { IsActive: true, RequiresDeployment: true };

    private void NotifyFilterState()
    {
        OnPropertyChanged(nameof(HasFilters));
        OnPropertyChanged(nameof(TraceLabel));
        OnPropertyChanged(nameof(ContentEmptyLabel));
        OnPropertyChanged(nameof(EmptyCategory));
        OnPropertyChanged(nameof(ShowAddContent));
        OnPropertyChanged(nameof(ShowManagement));
        OnPropertyChanged(nameof(HasOrderDescription));
    }

    /// <summary>Whether only entries with an entry-level conflict are visible.</summary>
    public bool IssuesOnly
    {
        get => _issuesOnly;
        set
        {
            if (SetProperty(ref _issuesOnly, value))
                RefreshContent();
        }
    }

    /// <summary>Entries of the selected profile after active search and toggle filters, in active
    /// load order when the profile supports ordering; an equivalent refresh keeps the same
    /// list instance.</summary>
    public IReadOnlyList<WorkspaceContentEntryViewModel> VisibleEntries => _visibleEntries;

    /// <summary>Entry count summary for the selected profile. Unfiltered it reads
    /// <c>enabled of total enabled</c>; when a filter is active it also includes the enabled and
    /// shown counts within the filtered rows and the total profile entry count.</summary>
    public string ContentCountLabel
    {
        get => _contentCountLabel;
        private set => SetProperty(ref _contentCountLabel, value);
    }

    /// <summary>Whether the selected profile reports any conflict or warning.</summary>
    public bool HasIssues => _contentIssues.Count > 0;

    /// <summary>Profile conflicts followed by non-blank warnings; independent of entry filters.</summary>
    public IReadOnlyList<string> ContentIssues => _contentIssues;

    /// <summary>Whether the selected profile's game supports computing its own order.</summary>
    public bool CanSort
    {
        get => _canSort;
        private set => SetProperty(ref _canSort, value);
    }

    /// <summary>Rebuilds the content browser for the current selected profile. Filters and
    /// conflict rows are reset only when the selected game or profile id changes; equivalent
    /// projections keep filters and unchanged list instances.</summary>
    private void RefreshContent()
    {
        var selected = SelectedProfile;
        var profile = selected?.Profile;
        OnPropertyChanged(nameof(OrderDescription));
        OnPropertyChanged(nameof(RequiresDeployment));
        if (profile is null)
        {
            _contentGameId = null;
            _contentInstanceId = null;
            _hasContentIdentity = false;
            ResetContentFilters();
            ReplaceVisibleEntries(NoEntries);
            NotifyFilterState();
            ReplaceContentIssues(NoIssues);
            ContentCountLabel = string.Empty;
            CanSort = false;
            return;
        }

        var sameIdentity = _hasContentIdentity
            && string.Equals(_contentGameId, profile.GameId, StringComparison.Ordinal)
            && string.Equals(_contentInstanceId, profile.InstanceId, StringComparison.Ordinal);
        if (!sameIdentity)
        {
            _contentGameId = profile.GameId;
            _contentInstanceId = profile.InstanceId;
            _hasContentIdentity = true;
            ResetContentFilters();
        }

        ResolveTrace(profile);
        var entries = selected!.Entries ?? NoEntries;
        var query = _contentSearch.Trim();
        var filterActive = HasFilters;
        var visible = new List<WorkspaceContentEntryViewModel>(entries.Count);
        var visibleEnabled = 0;
        var totalEnabled = 0;
        var total = 0;
        var kind = Category?.Kind;
        foreach (var entry in entries)
        {
            if (kind is not null && !string.Equals(kind, entry.Kind, StringComparison.OrdinalIgnoreCase))
                continue;
            total++;
            if (entry.Enabled)
                totalEnabled++;
            if (_tracedIds is not null && !_tracedIds.Contains(entry.Id))
                continue;
            if (_enabledFilter is { } enabled && entry.Enabled != enabled)
                continue;
            if (_pinnedOnly && !entry.Pinned)
                continue;
            if (_badgeFilter is not null && entry.Badge?.Label != _badgeFilter)
                continue;
            if (_issuesOnly && !entry.HasIssue)
                continue;
            if (query.Length > 0 && !MatchesContentEntry(entry, query))
                continue;
            visible.Add(entry);
            if (entry.Enabled)
                visibleEnabled++;
        }

        ReplaceVisibleEntries(visible);
        NotifyFilterState();
        ContentCountLabel = total == 0 ? string.Empty : filterActive
            ? string.Create(
                CultureInfo.InvariantCulture,
                $"{visibleEnabled} of {visible.Count} enabled · {visible.Count} of {total} shown")
            : string.Create(
                CultureInfo.InvariantCulture,
                $"{totalEnabled} of {total} enabled");

        var conflicts = profile.Conflicts ?? [];
        var warnings = profile.Warnings ?? [];
        var issueCount = 0;
        foreach (var conflict in conflicts)
        {
            if (conflict is not null)
                issueCount++;
        }
        foreach (var warning in warnings)
        {
            if (!string.IsNullOrWhiteSpace(warning))
                issueCount++;
        }
        if (issueCount == 0)
        {
            ReplaceContentIssues(NoIssues);
        }
        else
        {
            var issues = new List<string>(issueCount);
            foreach (var conflict in conflicts)
            {
                if (conflict is not null)
                    issues.Add(WorkspaceContentProfileViewModel.FormatConflict(conflict));
            }
            foreach (var warning in warnings)
            {
                if (!string.IsNullOrWhiteSpace(warning))
                    issues.Add(warning.Trim());
            }
            ReplaceContentIssues(issues.ToArray());
        }

        CanSort = profile.Edit?.Sort == true;
    }

    private void ResetContentFilters()
    {
        ResetTrace();
        if (_contentSearch.Length > 0)
        {
            _contentSearch = string.Empty;
            OnPropertyChanged(nameof(ContentSearch));
        }
        if (_enabledFilter.HasValue)
        {
            _enabledFilter = null;
            OnPropertyChanged(nameof(EnabledOnly));
            OnPropertyChanged(nameof(DisabledOnly));
        }
        if (_pinnedOnly)
        {
            _pinnedOnly = false;
            OnPropertyChanged(nameof(PinnedOnly));
        }
        if (_badgeFilter is not null)
        {
            _badgeFilter = null;
            OnPropertyChanged(nameof(BadgeFilter));
        }
        if (_issuesOnly)
        {
            _issuesOnly = false;
            OnPropertyChanged(nameof(IssuesOnly));
        }
    }

    private static bool MatchesContentEntry(WorkspaceContentEntryViewModel entry, string query) =>
        entry.Name.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Id.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Detail.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Presentation.Caption.Contains(query, StringComparison.OrdinalIgnoreCase)
        || entry.Badge?.Label.Contains(query, StringComparison.OrdinalIgnoreCase) == true;

    private void ReplaceVisibleEntries(IReadOnlyList<WorkspaceContentEntryViewModel> entries)
    {
        if (_visibleEntries.Count == entries.Count)
        {
            // A value update is not a new query. Keep the list, scroll position and
            // unaffected containers; a filter, reorder or scope change gets a new source.
            var index = 0;
            while (index < entries.Count && _visibleEntries[index].Id == entries[index].Id
                && _visibleEntries[index].GameId == entries[index].GameId
                && _visibleEntries[index].InstanceId == entries[index].InstanceId) index++;
            if (index == entries.Count)
            {
                if (_visibleEntries is ObservableCollection<WorkspaceContentEntryViewModel> rows)
                    for (var i = 0; i < rows.Count; i++)
                        if (rows[i] != entries[i]) rows[i] = entries[i];
                return;
            }
        }
        _visibleEntries = entries.Count == 0 ? NoEntries : new ObservableCollection<WorkspaceContentEntryViewModel>(entries);
        OnPropertyChanged(nameof(VisibleEntries));
    }

    private void ReplaceContentIssues(IReadOnlyList<string> issues)
    {
        if (SameStrings(_contentIssues, issues))
            return;
        _contentIssues = issues;
        OnPropertyChanged(nameof(ContentIssues));
        OnPropertyChanged(nameof(HasIssues));
    }

    private static bool SameStrings(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        if (ReferenceEquals(left, right))
            return true;
        if (left.Count != right.Count)
            return false;
        for (var index = 0; index < left.Count; index++)
        {
            if (!string.Equals(left[index], right[index], StringComparison.Ordinal))
                return false;
        }
        return true;
    }
}
