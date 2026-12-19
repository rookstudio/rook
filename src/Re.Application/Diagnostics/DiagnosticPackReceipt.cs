using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Re.Application.Diagnostics;

internal static class DiagnosticAssetOrigins
{
    internal const string Local = "local";
    internal const string Registry = "registry";

    internal static bool IsKnown(string? value) =>
        string.Equals(value, Local, StringComparison.Ordinal)
        || string.Equals(value, Registry, StringComparison.Ordinal);
}

/// <summary>The small receipt written beside an installed data-only package. It records the
/// whole-archive digest and origin outside the payload so revocation can match
/// <c>(id, version, sha256)</c> and so a local install cannot masquerade as a registry package.</summary>
internal sealed record DiagnosticAssetReceipt(
    int SchemaVersion,
    string Id,
    string Version,
    string Kind,
    string Sha256,
    string Origin,
    bool RegistrySigned,
    string Entry)
{
    internal const int CurrentSchemaVersion = 1;
}

internal static class DiagnosticAssetReceiptStore
{
    internal const string DirectoryName = ".receipts";
    private const int MaximumReceiptBytes = 8 * 1024;

    private static readonly UTF8Encoding StrictUtf8 = new(
        encoderShouldEmitUTF8Identifier: false,
        throwOnInvalidBytes: true);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = false,
    };

    internal static string DirectoryFor(string assetRoot) =>
        Path.Combine(Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot)), DirectoryName);

    internal static string PathFor(string assetRoot, string id) =>
        Path.Combine(DirectoryFor(assetRoot), id + ".json");

    internal static DiagnosticAssetReceipt? Read(string assetRoot, string id) =>
        Read(assetRoot, id, out _);

    internal static DiagnosticAssetReceipt? Read(
        string assetRoot,
        string id,
        out string? error)
    {
        error = null;
        if (!IsSafeId(id))
        {
            error = "receipt id is unsafe";
            return null;
        }

        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
        if (!Directory.Exists(root))
            return null;
        if (DiagnosticPathSafety.HasReparsePoint(root, root))
        {
            error = "the asset root is a link";
            return null;
        }
        var directory = DirectoryFor(assetRoot);
        if (!DiagnosticPathSafety.DirectoryExistsOrIsLink(directory))
            return null;
        if (DiagnosticPathSafety.HasReparsePoint(directory, root))
        {
            error = "the receipt directory is a link";
            return null;
        }
        var path = PathFor(assetRoot, id);
        if (!DiagnosticPathSafety.ExistsOrIsLink(path))
            return null;
        if (DiagnosticPathSafety.HasReparsePoint(path, root))
        {
            error = "the receipt file is a link";
            return null;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length > MaximumReceiptBytes)
            {
                error = "the receipt is larger than its bound";
                return null;
            }
            var json = File.ReadAllText(path, StrictUtf8);
            var receipt = JsonSerializer.Deserialize<DiagnosticAssetReceipt>(json, Json);
            if (!IsValid(receipt))
            {
                error = "the receipt is not valid";
                return null;
            }
            return receipt;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or JsonException
            or DecoderFallbackException
            or ArgumentException
            or NotSupportedException)
        {
            error = "the receipt could not be read";
            return null;
        }
    }

    internal static void Write(string assetRoot, DiagnosticAssetReceipt receipt)
    {
        ArgumentNullException.ThrowIfNull(receipt);
        if (!IsValid(receipt))
            throw new ArgumentException("The asset receipt is not valid.", nameof(receipt));
        var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
        Directory.CreateDirectory(root);
        if (DiagnosticPathSafety.HasReparsePoint(root, root))
            throw new IOException("The asset root is a link; receipts are never written through it.");
        var directory = DirectoryFor(assetRoot);
        Directory.CreateDirectory(directory);
        if (DiagnosticPathSafety.HasReparsePoint(directory, root))
            throw new IOException("The receipt directory is a link; receipts are never written through it.");
        var path = PathFor(assetRoot, receipt.Id);
        if (DiagnosticPathSafety.ExistsOrIsLink(path)
            && DiagnosticPathSafety.HasReparsePoint(path, root))
        {
            throw new IOException("The receipt file is a link; receipts are never written through it.");
        }
        var temporary = path + "." + Guid.NewGuid().ToString("n") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(receipt, Json), StrictUtf8);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            try
            {
                if (File.Exists(temporary))
                    File.Delete(temporary);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    internal static void Delete(string assetRoot, string id)
    {
        if (!IsSafeId(id))
            return;
        try
        {
            var root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(assetRoot));
            if (!Directory.Exists(root)
                || DiagnosticPathSafety.HasReparsePoint(root, root))
            {
                return;
            }
            var directory = DirectoryFor(assetRoot);
            if (!DiagnosticPathSafety.DirectoryExistsOrIsLink(directory)
                || DiagnosticPathSafety.HasReparsePoint(directory, root))
            {
                return;
            }
            var path = PathFor(assetRoot, id);
            if (!DiagnosticPathSafety.ExistsOrIsLink(path)
                || DiagnosticPathSafety.HasReparsePoint(path, root))
            {
                return;
            }
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    internal static bool IsValid(DiagnosticAssetReceipt? receipt) =>
        receipt is not null
        && receipt.SchemaVersion == DiagnosticAssetReceipt.CurrentSchemaVersion
        && IsSafeId(receipt.Id)
        && DiagnosticVersion.IsWellFormed(receipt.Version)
        && receipt.Kind is "theme" or "locale" or "diagnostics"
        && IsSha256(receipt.Sha256)
        && DiagnosticAssetOrigins.IsKnown(receipt.Origin)
        && !string.IsNullOrWhiteSpace(receipt.Entry)
        && receipt.Entry.Length <= 128
        && receipt.Entry.All(character => !char.IsControl(character));

    private static bool IsSafeId(string? id) =>
        id is { Length: > 0 and <= 64 }
        && char.IsAsciiLetterOrDigit(id[0])
        && id.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '-' or '_' or '.');

    private static bool IsSha256(string? value) =>
        value is { Length: 64 } && value.All(char.IsAsciiHexDigit);
}
