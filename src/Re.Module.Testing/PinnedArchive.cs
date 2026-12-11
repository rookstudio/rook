using System.Security.Cryptography;
using Re.GameKit;
using Re.Product;

namespace Re.Module.Testing;

/// <summary>Stable refusals from the pinned-archive harness.</summary>
public static class PinnedArchiveErrorCodes
{
    /// <summary>The archive does not match the digest the fixture pinned.</summary>
    public const string DigestMismatch = "content.fixture.digest-mismatch";

    /// <summary>The archive is missing or cannot be read.</summary>
    public const string Unreadable = "content.fixture.unreadable";

    /// <summary>An apply request names a different archive than the fixture pinned.</summary>
    public const string ArchiveMismatch = "content.fixture.archive-mismatch";
}

/// <summary>One fixture archive and the SHA-256 it is pinned to. The harness verifies the bytes
/// before an installer or FOMOD planner sees them, so a test never runs against a stale or
/// substituted download.</summary>
public sealed record PinnedArchive(string Path, string Sha256)
{
    /// <summary>Verifies the archive exists and its bytes hash to <see cref="Sha256"/>.</summary>
    public async Task VerifyAsync(CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Path);
        if (string.IsNullOrWhiteSpace(Sha256) || Sha256.Length != 64
            || !Sha256.All(char.IsAsciiHexDigit))
        {
            throw new PinnedArchiveException(
                PinnedArchiveErrorCodes.DigestMismatch,
                $"Pinned archive digest '{Sha256}' is not a 64-character SHA-256.");
        }

        string actual;
        try
        {
            actual = await AtomicFile.Sha256Async(Path, ct).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new PinnedArchiveException(
                PinnedArchiveErrorCodes.Unreadable,
                $"Fixture archive '{Path}' cannot be read: {exception.Message}");
        }

        if (!string.Equals(actual, Sha256, StringComparison.OrdinalIgnoreCase))
        {
            throw new PinnedArchiveException(
                PinnedArchiveErrorCodes.DigestMismatch,
                $"Fixture archive '{Path}' hashes to {actual}; the fixture pins {Sha256}.");
        }
    }
}

/// <summary>Runs a game module's installer or FOMOD planner against a pinned archive without a
/// network or a game install. The caller supplies the same headless mappings and choices the
/// product command uses; the harness only enforces the digest and the archive identity.</summary>
public static class PinnedArchiveHarness
{
    /// <summary>Verifies the pin, then builds an installer plan.</summary>
    public static async Task<ContentArchiveInstallPlan> PlanAsync(
        IContentInstaller installer,
        PinnedArchive archive,
        string instanceId,
        IReadOnlyList<ContentArchiveMapping> mappings,
        ContentInstallChoices choices,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(archive);
        await archive.VerifyAsync(ct).ConfigureAwait(false);
        return await installer.PlanAsync(
            instanceId,
            archive.Path,
            mappings,
            choices,
            ct).ConfigureAwait(false);
    }

    /// <summary>Verifies the pin and that the request names the same archive, then applies it.</summary>
    public static async Task<ContentArchiveInstallResult> ApplyAsync(
        IContentInstaller installer,
        PinnedArchive archive,
        ContentArchiveInstallRequest request,
        IProgress<ContentApplyProgress>? progress = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(installer);
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(request);
        if (!string.Equals(
                System.IO.Path.GetFullPath(request.ArchivePath),
                System.IO.Path.GetFullPath(archive.Path),
                StringComparison.Ordinal))
        {
            throw new PinnedArchiveException(
                PinnedArchiveErrorCodes.ArchiveMismatch,
                $"The apply request names '{request.ArchivePath}', not the pinned archive "
                + $"'{archive.Path}'.");
        }

        await archive.VerifyAsync(ct).ConfigureAwait(false);
        return await installer.ApplyAsync(request, progress, ct).ConfigureAwait(false);
    }

    /// <summary>Verifies the pin, then reads the archive's FOMOD plan.</summary>
    public static async Task<ContentFomodPlan> PlanFomodAsync(
        PinnedArchive archive,
        string? gameVersion,
        ContentInstallChoices choices,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        await archive.VerifyAsync(ct).ConfigureAwait(false);
        return await ContentFomodPlanner.PlanAsync(
            archive.Path,
            gameVersion,
            choices,
            ct).ConfigureAwait(false);
    }
}

/// <summary>A fixture refusal with a stable code a test can assert without parsing prose.</summary>
public sealed class PinnedArchiveException(string code, string message) : Exception(message)
{
    /// <summary>The stable refusal code.</summary>
    public string Code { get; } = code;
}
