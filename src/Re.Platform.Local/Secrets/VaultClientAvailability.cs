namespace Re.Platform.Local.Secrets;

/// <summary>Availability of the operating-system credential vault client, decided without performing
/// any secret operation.</summary>
public enum VaultClientAvailability
{
    /// <summary>The vault client executable is resolvable on the current PATH.</summary>
    Available,
    /// <summary>The vault client executable is not installed.</summary>
    Unavailable,
    /// <summary>Availability could not be determined without touching secrets.</summary>
    Unknown,
}
