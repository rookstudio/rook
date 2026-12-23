using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace Rook.Desktop.Core.Common;

/// <summary>Minimal BCL-only change notification base for toolkit-neutral view models. Keeping
/// this in Core avoids a third-party MVVM package and its source-generation dependencies.</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    /// <summary>Raised when a bindable property changes; an empty name means every property.</summary>
    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raises <see cref="PropertyChanged"/> for the named property.</summary>
    protected void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName ?? string.Empty));

    /// <summary>Notifies bindings after a batched refresh.</summary>
    protected void OnAllPropertiesChanged() => OnPropertyChanged(string.Empty);

    /// <summary>Assigns a field and raises a notification when the value changed.</summary>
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
}
