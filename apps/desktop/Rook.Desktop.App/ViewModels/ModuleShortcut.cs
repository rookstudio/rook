using Respect.Avalonia.UI;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Sidebar shortcut to one installed provider.</summary>
public sealed class ModuleShortcut(string id, Func<Task> open) : ObservableObject
{
    private bool _current;

    /// <summary>Inventory identity used for navigation and local preferences.</summary>
    public string Id { get; } = id;
    /// <summary>Readable label for the inventory id.</summary>
    public string Name { get; } = char.ToUpperInvariant(id[0]) + id[1..].Replace('-', ' ');
    /// <summary>Provider pictogram.</summary>
    public GlyphKind Icon => Id switch
    {
        "sharing" => GlyphKind.Layers,
        "netplay" => GlyphKind.Radio,
        "notes" => GlyphKind.Notebook,
        _ => GlyphKind.Modules,
    };
    /// <summary>Open the provider in the module manager.</summary>
    public AsyncRelayCommand Open { get; } = new(open);
    /// <summary>Whether the provider is selected in the current route.</summary>
    public bool Current { get => _current; internal set => SetProperty(ref _current, value); }
}
