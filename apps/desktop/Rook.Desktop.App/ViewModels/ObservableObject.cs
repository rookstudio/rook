using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Rook.Desktop.App.ViewModels;

/// <summary>Minimal UI-thread-bound observable base for the App adapter layer.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <inheritdoc />
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Sets a backing field and raises a named property notification when it changed.</summary>
    protected bool SetProperty<T>(
        ref T field,
        T value,
        [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    /// <summary>Raises a property changed notification.</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    /// <summary>Raises a wildcard notification after a batched refresh.</summary>
    protected void OnAllPropertiesChanged() => OnPropertyChanged(string.Empty);
}
