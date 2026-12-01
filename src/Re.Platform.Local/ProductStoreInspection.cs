namespace Re.Platform.Local;

/// <summary>Result of the SQLite integrity verdict a read-only inspection reports.</summary>
public enum ProductStoreIntegrity
{
    /// <summary>No check ran, as when the database file does not exist.</summary>
    NotChecked = 0,
    /// <summary><c>PRAGMA quick_check</c> found no damage.</summary>
    Ok = 1,
    /// <summary><c>PRAGMA quick_check</c> reported damage or inconsistency.</summary>
    Failed = 2,
    /// <summary>The file could not be opened or the check could not run.</summary>
    Unreadable = 3,
}

/// <summary>Read-only snapshot of durable product state at one path, produced without creating or
/// modifying the database. A doctor renders <see cref="Message"/> and a start-up path may refuse on
/// <see cref="UserVersion"/> exceeding <see cref="SupportedVersion"/>.</summary>
/// <param name="Exists">Whether a database file is present at the inspected path.</param>
/// <param name="UserVersion">The file's <c>PRAGMA user_version</c>, or null when it is absent, unreadable, or not a database.</param>
/// <param name="SupportedVersion">The newest schema this build reads and writes.</param>
/// <param name="Integrity">Verdict of the read-only integrity check.</param>
/// <param name="Message">Human-readable state with the next action to take.</param>
public sealed record ProductStoreInspection(
    bool Exists,
    int? UserVersion,
    int SupportedVersion,
    ProductStoreIntegrity Integrity,
    string Message);
