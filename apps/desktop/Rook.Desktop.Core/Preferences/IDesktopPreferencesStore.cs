namespace Rook.Desktop.Core.Preferences;

/// <summary>Reads and writes locally stored desktop preferences without touching daemon product
/// settings or platform internals.</summary>
public interface IDesktopPreferencesStore
{
    /// <summary>Loads preferences, returning defaults when no stored file exists or it is corrupt.</summary>
    Task<DesktopPreferences> LoadAsync(CancellationToken ct = default);

    /// <summary>Persists preferences atomically to the configured location.</summary>
    Task SaveAsync(DesktopPreferences preferences, CancellationToken ct = default);

    /// <summary>Atomically loads, transforms and persists preferences under the store's write
    /// gate so concurrent updates cannot clobber each other. The callback returns the updated
    /// preferences and must not call back into the store.</summary>
    Task<DesktopPreferences> UpdateAsync(
        Func<DesktopPreferences, DesktopPreferences> update,
        CancellationToken ct = default);
}
