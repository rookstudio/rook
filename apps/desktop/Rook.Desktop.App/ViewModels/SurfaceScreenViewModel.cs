using Re.Product;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Dynamically projected navigation entry for one ordinary version 1 module surface.</summary>
public sealed class SurfaceNavItem : ObservableObject, IDesktopDestination
{
    private bool _isCurrent;

    /// <summary>Creates a navigation entry that opens the surface route.</summary>
    public SurfaceNavItem(ModuleSurface surface, Action<string> open)
    {
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(open);
        Screen = surface;
        Id = surface.Id;
        Title = DisplayTitle(surface);
        Open = new RelayCommand(() => open(Id));
    }

    /// <summary>Qualified surface id.</summary>
    public string Id { get; }

    /// <summary>Readable surface title.</summary>
    public string Title { get; }

    internal ModuleSurface Screen { get; }
    ModuleSurface IDesktopDestination.Screen => Screen;
    System.Windows.Input.ICommand IDesktopDestination.Open => Open;
    internal IDesktopSurface? Companion { get; init; }

    internal bool Matches(ModuleSurface other) =>
        ReferenceEquals(Screen, other) || (Companion is not IDesktopPlacements
            && Id == other.Id && Title == DisplayTitle(other)
            && (Screen.Mounts ?? []).SequenceEqual(other.Mounts ?? [])
            && (Screen.Mounts is null) == (other.Mounts is null)
            && (Screen.Mounts is null || !Screen.Mounts.Any(m => m.SectionId is not null)
                || (Screen.Sections.Count == other.Sections.Count
                    && Screen.Sections.Zip(other.Sections).All(pair =>
                        pair.First.Id == pair.Second.Id && pair.First.Title == pair.Second.Title
                        && pair.First.Items.SequenceEqual(pair.Second.Items)))));

    /// <summary>Command navigating to this surface.</summary>
    public RelayCommand Open { get; }

    /// <summary>Whether the current route is this surface.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => SetProperty(ref _isCurrent, value);
    }

    internal static string DisplayTitle(ModuleSurface surface) =>
        string.IsNullOrWhiteSpace(surface.Title) ? surface.Id : surface.Title;
}

/// <summary>One projected surface section.</summary>
public sealed class SurfaceSectionViewModel
{
    /// <summary>Creates a section projection.</summary>
    public SurfaceSectionViewModel(string id, string title, IReadOnlyList<SurfaceItemViewModel> items)
    {
        Id = id;
        Title = title;
        Items = items;
    }

    /// <summary>Section id.</summary>
    public string Id { get; }

    /// <summary>Section title.</summary>
    public string Title { get; }

    /// <summary>Ordered section items.</summary>
    public IReadOnlyList<SurfaceItemViewModel> Items { get; }

    /// <summary>Whether this section has at least one item.</summary>
    public bool HasItems => Items.Count > 0;
}

/// <summary>One projected surface item; items carrying a game id open that game workspace.</summary>
public sealed class SurfaceItemViewModel : ObservableObject
{
    private bool _isSelected;

    /// <summary>Creates an item projection with its activate command.</summary>
    public SurfaceItemViewModel(
        string sectionId,
        SurfaceItem item,
        Action<SurfaceItemViewModel> activate)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(activate);
        SectionId = sectionId;
        Id = item.Id ?? string.Empty;
        Title = string.IsNullOrWhiteSpace(item.Title)
            ? string.IsNullOrWhiteSpace(item.Id) ? "Untitled" : item.Id
            : item.Title;
        Subtitle = item.Subtitle ?? string.Empty;
        GameId = item.GameId;
        ActivateCommand = new RelayCommand(() => activate(this));
    }

    /// <summary>Owning section id.</summary>
    public string SectionId { get; }

    /// <summary>Item id.</summary>
    public string Id { get; }

    /// <summary>Display title.</summary>
    public string Title { get; }

    /// <summary>Optional secondary text.</summary>
    public string Subtitle { get; }

    /// <summary>Optional game workspace id; blank or null items are informational only.</summary>
    public string? GameId { get; }

    /// <summary>Whether secondary text is present.</summary>
    public bool HasSubtitle => Subtitle.Length > 0;

    /// <summary>Whether activating this item opens a game workspace.</summary>
    public bool CanOpen => !string.IsNullOrWhiteSpace(GameId);

    /// <summary>Selects and optionally opens the item.</summary>
    public RelayCommand ActivateCommand { get; }

    /// <summary>Whether this item is the current keyboard/gamepad selection.</summary>
    public bool IsSelected
    {
        get => _isSelected;
        internal set => SetProperty(ref _isSelected, value);
    }
}

/// <summary>Projects one module surface into navigable sections and items. It only forwards the
/// open-game and refresh intent supplied by the shell; the host keeps layout, routing and safety.</summary>
public sealed class SurfaceScreenViewModel : ObservableObject
{
    private readonly Action<string> _openGame;
    private IReadOnlyList<SurfaceSectionViewModel> _sections = [];
    private IReadOnlyList<SurfaceItemViewModel> _items = [];
    private string _surfaceId = string.Empty;
    private string _title = "Surface";
    private int _selectedIndex = -1;
    private bool _isActive;
    private bool _isLoading;
    private bool _isUnavailable;

    /// <summary>Creates the renderer projection with shell-owned commands.</summary>
    public SurfaceScreenViewModel(Action<string> openGame, Func<Task> refresh)
    {
        ArgumentNullException.ThrowIfNull(openGame);
        ArgumentNullException.ThrowIfNull(refresh);
        _openGame = openGame;
        RefreshCommand = new AsyncRelayCommand(refresh);
    }

    /// <summary>Read-only refresh routed through the shell's active route refresh.</summary>
    public AsyncRelayCommand RefreshCommand { get; }

    /// <summary>Qualified surface id currently projected, when known.</summary>
    public string SurfaceId => _surfaceId;

    /// <summary>Display title of the projected surface.</summary>
    public string Title => _title;

    /// <summary>Ordered sections of the projected surface.</summary>
    public IReadOnlyList<SurfaceSectionViewModel> Sections => _sections;

    /// <summary>Items in reading order, used by keyboard and gamepad selection.</summary>
    public IReadOnlyList<SurfaceItemViewModel> Items => _items;

    /// <summary>Current item index, or -1 when empty.</summary>
    public int SelectedIndex => _selectedIndex;

    /// <summary>Current selected item, or null when empty.</summary>
    public SurfaceItemViewModel? SelectedItem =>
        _selectedIndex >= 0 && _selectedIndex < _items.Count ? _items[_selectedIndex] : null;

    /// <summary>Whether the owning route is active.</summary>
    public bool IsActive => _isActive;

    /// <summary>Whether the surface is still loading with the shared library.</summary>
    public bool IsLoading => _isLoading;

    /// <summary>Whether the route references a surface that is no longer available.</summary>
    public bool IsUnavailable => _isUnavailable;

    /// <summary>Whether sections exist to render.</summary>
    public bool HasSections => _sections.Count > 0;

    /// <summary>Whether an active loaded surface has no sections to render.</summary>
    public bool IsEmpty => _isActive && !_isLoading && !_isUnavailable && _sections.Count == 0;

    /// <summary>Projects an authoritative surface, preserving selection by section/item id when
    /// the same surface is refreshed in place.</summary>
    public void Project(ModuleSurface surface, bool active)
    {
        ArgumentNullException.ThrowIfNull(surface);
        var sameSurface = !_isUnavailable
            && string.Equals(_surfaceId, surface.Id, StringComparison.Ordinal);
        var previous = sameSurface ? SelectedItem : null;
        var sections = new List<SurfaceSectionViewModel>();
        var items = new List<SurfaceItemViewModel>();
        foreach (var section in surface.Sections ?? [])
        {
            if (section is null)
                continue;
            var sectionId = section.Id ?? string.Empty;
            var sectionItems = new List<SurfaceItemViewModel>();
            foreach (var item in section.Items ?? [])
            {
                if (item is null)
                    continue;
                var projected = new SurfaceItemViewModel(sectionId, item, ActivateItem);
                sectionItems.Add(projected);
                items.Add(projected);
            }
            sections.Add(new SurfaceSectionViewModel(
                sectionId,
                string.IsNullOrWhiteSpace(section.Title) ? sectionId : section.Title,
                sectionItems));
        }
        _surfaceId = surface.Id;
        _title = SurfaceNavItem.DisplayTitle(surface);
        _sections = sections;
        _items = items;
        _isActive = active;
        _isLoading = false;
        _isUnavailable = false;
        _selectedIndex = -1;
        var index = -1;
        if (previous is not null)
        {
            for (var candidate = 0; candidate < _items.Count; candidate++)
            {
                if (!string.Equals(_items[candidate].SectionId, previous.SectionId, StringComparison.Ordinal)
                    || !string.Equals(_items[candidate].Id, previous.Id, StringComparison.Ordinal))
                {
                    continue;
                }
                index = candidate;
                break;
            }
        }
        if (index < 0 && _items.Count > 0)
            index = 0;
        SetSelectedIndex(index, notify: false);
        OnAllPropertiesChanged();
    }

    /// <summary>Marks the route as loading before the shared library snapshot arrives.</summary>
    public void ShowLoading(string surfaceId, bool active = true)
    {
        _surfaceId = surfaceId;
        _title = "Surface";
        _sections = [];
        _items = [];
        _selectedIndex = -1;
        _isActive = active;
        _isLoading = true;
        _isUnavailable = false;
        OnAllPropertiesChanged();
    }

    /// <summary>Marks a stale or unsupported route as unavailable.</summary>
    public void ShowUnavailable(string surfaceId, bool active = true)
    {
        _surfaceId = surfaceId;
        _title = "Surface";
        _sections = [];
        _items = [];
        _selectedIndex = -1;
        _isActive = active;
        _isLoading = false;
        _isUnavailable = true;
        OnAllPropertiesChanged();
    }

    /// <summary>Leaves the route active flag false while retaining the last projection and
    /// selection so returning to the same surface restores them.</summary>
    public void Deactivate()
    {
        if (!_isActive)
            return;
        _isActive = false;
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(IsEmpty));
    }

    /// <summary>Selects an item without opening it.</summary>
    public bool Select(SurfaceItemViewModel? item)
    {
        if (item is null)
            return false;
        for (var index = 0; index < _items.Count; index++)
        {
            if (!ReferenceEquals(_items[index], item))
                continue;
            SetSelectedIndex(index);
            return true;
        }
        return false;
    }

    /// <summary>Moves the current selection by the supplied number of items.</summary>
    public bool MoveSelection(int delta)
    {
        if (_items.Count == 0)
            return false;
        var index = _selectedIndex < 0 ? 0 : Math.Clamp(_selectedIndex + delta, 0, _items.Count - 1);
        SetSelectedIndex(index);
        return true;
    }

    /// <summary>Moves to the first item of the next or previous non-empty section.</summary>
    public bool MoveSection(int delta)
    {
        if (_sections.Count == 0)
            return false;
        var currentSectionId = SelectedItem?.SectionId;
        var sectionIndex = 0;
        if (currentSectionId is not null)
        {
            for (var index = 0; index < _sections.Count; index++)
            {
                if (!string.Equals(_sections[index].Id, currentSectionId, StringComparison.Ordinal))
                    continue;
                sectionIndex = index;
                break;
            }
        }
        var next = sectionIndex + delta;
        while (next >= 0 && next < _sections.Count && _sections[next].Items.Count == 0)
            next += delta;
        if (next < 0 || next >= _sections.Count || _sections[next].Items.Count == 0)
            return false;
        return Select(_sections[next].Items[0]);
    }

    /// <summary>Selects the first item.</summary>
    public bool SelectFirst()
    {
        if (_items.Count == 0)
            return false;
        SetSelectedIndex(0);
        return true;
    }

    /// <summary>Selects the last item.</summary>
    public bool SelectLast()
    {
        if (_items.Count == 0)
            return false;
        SetSelectedIndex(_items.Count - 1);
        return true;
    }

    /// <summary>Activates the selected item; items carrying a game id open that game workspace.
    /// Returns false only when there is nothing selected.</summary>
    public bool ActivateSelected()
    {
        var item = SelectedItem;
        if (item is null)
            return false;
        if (item.CanOpen)
            _openGame(item.GameId!);
        return true;
    }

    private void ActivateItem(SurfaceItemViewModel item)
    {
        Select(item);
        if (item.CanOpen)
            _openGame(item.GameId!);
    }

    private void SetSelectedIndex(int index, bool notify = true)
    {
        index = _items.Count == 0 ? -1 : Math.Clamp(index, 0, _items.Count - 1);
        if (index == _selectedIndex)
            return;
        for (var candidate = 0; candidate < _items.Count; candidate++)
            _items[candidate].IsSelected = candidate == index;
        _selectedIndex = index;
        if (!notify)
            return;
        OnPropertyChanged(nameof(SelectedIndex));
        OnPropertyChanged(nameof(SelectedItem));
    }
}
