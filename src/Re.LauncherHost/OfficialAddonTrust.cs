using System.Security.Cryptography;
using Re.Modules;

namespace Re.LauncherHost;

/// <summary>The update-role anchors that authorize the official add-on snapshot: the embedded
/// update anchor (or <c>RL_UPDATE_TRUST_KEY</c>) and, during a rotation window, one optional
/// previous anchor from <c>RL_UPDATE_PREVIOUS_TRUST_KEY</c>. Only the update role signs this
/// document; module, registry and enrollment keys are never consulted.</summary>
internal sealed class OfficialAddonUpdateAnchors : IDisposable
{
    internal const string CurrentVariable = "RL_UPDATE_TRUST_KEY";
    internal const string PreviousVariable = "RL_UPDATE_PREVIOUS_TRUST_KEY";

    private OfficialAddonUpdateAnchors(IReadOnlyList<ECDsa> keys, string? error)
    {
        Keys = keys;
        Error = error;
    }

    internal IReadOnlyList<ECDsa> Keys { get; }

    internal string? Error { get; }

    internal static OfficialAddonUpdateAnchors Load(
        Func<string, string?>? read = null,
        string? currentPemOverride = null,
        string? previousPemOverride = null)
    {
        read ??= Environment.GetEnvironmentVariable;
        var keys = new List<ECDsa>(2);
        try
        {
            var currentPem = !string.IsNullOrWhiteSpace(currentPemOverride)
                ? currentPemOverride
                : ReadAnchorPem(read, CurrentVariable) ?? OfficialTrust.UpdatePublicKeyPem;
            if (ModuleTrustVerifier.TryImportPublicKey(currentPem, out var current, out var currentError)
                is false
                || current is null)
            {
                return new OfficialAddonUpdateAnchors(
                    [],
                    $"Official add-on update anchor is invalid: {currentError}");
            }
            keys.Add(current);
            var previousPem = !string.IsNullOrWhiteSpace(previousPemOverride)
                ? previousPemOverride
                : ReadAnchorPem(read, PreviousVariable);
            if (previousPem is not null)
            {
                if (ModuleTrustVerifier.TryImportPublicKey(previousPem, out var previous, out var previousError)
                    is false
                    || previous is null)
                {
                    Dispose(keys);
                    return new OfficialAddonUpdateAnchors(
                        [],
                        $"Official add-on previous update anchor is invalid: {previousError}");
                }
                keys.Add(previous);
            }
            return new OfficialAddonUpdateAnchors(keys, null);
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or CryptographicException)
        {
            Dispose(keys);
            return new OfficialAddonUpdateAnchors(
                [],
                $"Official add-on update anchor could not be loaded: {exception.Message}");
        }
    }

    private static string? ReadAnchorPem(Func<string, string?> read, string variable)
    {
        var path = read(variable);
        if (string.IsNullOrWhiteSpace(path))
            return null;
        try
        {
            return File.ReadAllText(path.Trim());
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            throw new IOException(
                $"{variable} anchor file '{path.Trim()}' could not be read: {exception.Message}",
                exception);
        }
    }

    private static void Dispose(IEnumerable<ECDsa> keys)
    {
        foreach (var key in keys)
            key.Dispose();
    }

    public void Dispose() => Dispose(Keys);
}
