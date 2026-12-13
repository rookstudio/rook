namespace Re.Product;

/// <summary>The compatibility facts another library module needs from the optional
/// <c>proton</c> compatibility module. The full managed-runner record, archives and prefix effects stay
/// in that module; this contract only answers which installed runner a recipe should name.</summary>
public sealed record CompatibilityRunner(
    string Id,
    string Kind,
    string Version,
    string Executable);

/// <summary>The narrow seam between the local recipe module and an optional compatibility
/// provider. The owner declares <c>library/compatibility@1</c>; a provider contributes an
/// implementation without referencing the owner module.</summary>
public interface ICompatibilityRuntime
{
    /// <summary>Finds one installed managed runner, or null when the id is unknown.</summary>
    Task<CompatibilityRunner?> FindRunnerAsync(string id, CancellationToken ct = default);
}

/// <summary>The stable managed-runner error codes shared by the compatibility commands and the
/// local recipe commands that select a managed runner.</summary>
public static class ManagedRunnerErrors
{
    public const string Invalid = "runner.invalid";
    public const string NotFound = "runner.not-found";
    public const string Duplicate = "runner.duplicate";
    public const string DownloadFailed = "runner.download-failed";
    public const string ChecksumMismatch = "runner.checksum-mismatch";
    public const string ArchiveInvalid = "runner.archive-invalid";
    public const string ExecutableMissing = "runner.executable-missing";
    public const string InstallFailed = "runner.install-failed";
    public const string CatalogEntryNotFound = "runner.catalog-missing";
    public const string ProviderConflict = "runner.provider-conflict";
    public const string ProviderDenied = "runner.provider-denied";
    public const string ProviderMisconfigured = "runner.provider-misconfigured";
    public const string ProviderFailed = "runner.provider-failed";
    public const string RemoveConfirmation = "runner.remove-confirmation";
    public const string InUse = "runner.in-use";
    public const string RemoveFailed = "runner.remove-failed";
}
