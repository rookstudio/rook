namespace Re.Platform.Local.Secrets;

/// <summary>Raised when the operating-system secret service cannot be reached.</summary>
public sealed class SecretVaultUnavailableException : InvalidOperationException
{
    /// <summary>Creates an unavailable-service failure with a non-secret diagnostic.</summary>
    public SecretVaultUnavailableException(string message)
        : base(message)
    {
    }
}

/// <summary>Raised when the operating-system secret collection is locked.</summary>
public sealed class SecretVaultLockedException : InvalidOperationException
{
    /// <summary>Creates a locked-collection failure with a non-secret diagnostic.</summary>
    public SecretVaultLockedException(string message)
        : base(message)
    {
    }
}

/// <summary>Raised when an opaque reference no longer names a stored secret.</summary>
public sealed class SecretNotFoundException : KeyNotFoundException
{
    /// <summary>Creates a missing-secret failure without disclosing the supplied reference.</summary>
    public SecretNotFoundException()
        : base("The requested secret does not exist in the operating-system secret service.")
    {
    }
}
